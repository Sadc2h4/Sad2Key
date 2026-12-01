using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;

namespace Sad2Key
{
    //-------------------------------------------------------------------------------
    // DSU（cemuhook）サーバー：コントローラー入力をUDPでDolphinなどのエミュレーターへ渡す
    // Dolphinの「Alternate Input Sources（DSU Client）」に 127.0.0.1 と同じポートを登録すると
    // コントローラーの一覧に「DSUClient/0～3」の機器として出る（パッド番号0～3の4台まで。1台ずつ別の番号で渡す）
    //-------------------------------------------------------------------------------
    internal sealed class DsuServer : IDisposable
    {
        public const int DefaultPort = 26770;
        public const int MaxPads = 4;

        private const ushort ProtocolVersion = 1001;
        private const uint MessageVersion = 0x100000;
        private const uint MessageListPorts = 0x100001;
        private const uint MessagePadData = 0x100002;
        private const int ClientTimeoutMilliseconds = 5000;

        private readonly UdpClient udp;
        private readonly uint serverId = (uint)Random.Shared.Next();
        private readonly Dictionary<IPEndPoint, ClientSubscription> clients = [];
        private readonly object stateLock = new();
        private readonly CancellationTokenSource cancellation = new();
        private readonly Task receiveTask;
        private readonly Task sendTask;
        private readonly DsuPadState[] states = [DsuPadState.Neutral, DsuPadState.Neutral, DsuPadState.Neutral, DsuPadState.Neutral];
        private readonly bool[] connected = new bool[MaxPads];          // つながっている（コントローラーを割り当てた）番号
        private readonly uint[] packetCounters = new uint[MaxPads];
        private bool disposed;

        public int Port { get; }

        //-------------------------------------------------------------------------------
        // つながっているクライアント（Dolphinなど）の数
        //-------------------------------------------------------------------------------
        public int ClientCount
        {
            get
            {
                lock (stateLock)
                {
                    ExpireClients();
                    return clients.Count;
                }
            }
        }

        //-------------------------------------------------------------------------------
        // サーバーを開始する処理（ポートが使用中なら SocketException）
        //-------------------------------------------------------------------------------
        public DsuServer(int port = DefaultPort)
        {
            Port = port;
            udp = new UdpClient(new IPEndPoint(IPAddress.Loopback, port));
            receiveTask = Task.Run(ReceiveLoop);
            sendTask = Task.Run(SendLoop);
        }

        //-------------------------------------------------------------------------------
        // コントローラーを割り当てる番号を決める処理（0～count−1 がつながっている扱い）
        //-------------------------------------------------------------------------------
        public void SetConnectedPadCount(int count)
        {
            lock (stateLock)
            {
                for (var pad = 0; pad < MaxPads; pad++)
                {
                    connected[pad] = pad < count;
                    states[pad] = DsuPadState.Neutral;
                }
            }
        }

        //-------------------------------------------------------------------------------
        // 指定の番号の入力を差し替えて，その番号を購読しているクライアントへすぐ送る処理
        //-------------------------------------------------------------------------------
        public void SetState(int pad, DsuPadState newState)
        {
            if (pad < 0 || pad >= MaxPads)
            {
                return;
            }

            lock (stateLock)
            {
                states[pad] = newState;
                Broadcast(pad);
            }
        }

        //-------------------------------------------------------------------------------
        // すべての番号を離した状態にして送る処理（止める前に押しっぱなしを残さない）
        //-------------------------------------------------------------------------------
        public void ReleaseAll()
        {
            lock (stateLock)
            {
                for (var pad = 0; pad < MaxPads; pad++)
                {
                    states[pad] = DsuPadState.Neutral;
                    Broadcast(pad);
                }
            }
        }

        //-------------------------------------------------------------------------------
        // クライアントからの要求（版・ポート一覧・入力の購読）を受ける処理
        //-------------------------------------------------------------------------------
        private async Task ReceiveLoop()
        {
            while (!cancellation.IsCancellationRequested)
            {
                UdpReceiveResult received;

                try
                {
                    received = await udp.ReceiveAsync(cancellation.Token);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                catch (ObjectDisposedException)
                {
                    return;
                }
                catch (SocketException)
                {
                    continue;                                               // 相手が閉じた時の ICMP などは無視する
                }

                try
                {
                    HandleRequest(received.Buffer, received.RemoteEndPoint);
                }
                catch
                {
                    // 壊れた要求は無視する
                }
            }
        }

        //-------------------------------------------------------------------------------
        // 入力が変わらなくても一定間隔（10ms）で送り続ける処理（Dolphin は届かないと切れたと見なす）
        //-------------------------------------------------------------------------------
        private async Task SendLoop()
        {
            while (!cancellation.IsCancellationRequested)
            {
                lock (stateLock)
                {
                    for (var pad = 0; pad < MaxPads; pad++)
                    {
                        Broadcast(pad);
                    }
                }

                try
                {
                    await Task.Delay(10, cancellation.Token);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
            }
        }

        //-------------------------------------------------------------------------------
        // 1つの要求を処理する処理
        //-------------------------------------------------------------------------------
        private void HandleRequest(byte[] data, IPEndPoint remote)
        {
            if (data.Length < 20 || data[0] != 'D' || data[1] != 'S' || data[2] != 'U' || data[3] != 'C')
            {
                return;
            }

            var payload = data.AsSpan(16);
            var messageType = BinaryPrimitives.ReadUInt32LittleEndian(payload);

            if (messageType == MessageVersion)
            {
                var body = new byte[6];
                BinaryPrimitives.WriteUInt32LittleEndian(body, MessageVersion);
                BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(4), ProtocolVersion);
                Send(body, remote);
                return;
            }

            if (messageType == MessageListPorts && payload.Length >= 8)
            {
                var count = BinaryPrimitives.ReadInt32LittleEndian(payload[4..]);

                for (var index = 0; index < count && index < 4 && 8 + index < payload.Length; index++)
                {
                    var body = new byte[16];
                    var pad = payload[8 + index];
                    BinaryPrimitives.WriteUInt32LittleEndian(body, MessageListPorts);

                    lock (stateLock)
                    {
                        WritePortInfo(body.AsSpan(4), pad, pad < MaxPads && connected[pad], false);
                    }

                    Send(body, remote);
                }

                return;
            }

            if (messageType == MessagePadData && payload.Length >= 12)
            {
                // 購読：flags 0＝全部の番号，1＝番号で指定，2＝MACで指定（MACの最後のバイトが 番号＋1）
                var flags = payload[4];
                var padId = payload[5];
                var macLast = payload[11];
                var now = Environment.TickCount64;

                lock (stateLock)
                {
                    if (!clients.TryGetValue(remote, out var subscription))
                    {
                        subscription = new ClientSubscription();
                        clients[remote] = subscription;
                    }

                    for (var pad = 0; pad < MaxPads; pad++)
                    {
                        var wanted = flags == 0 || ((flags & 1) != 0 && padId == pad) || ((flags & 2) != 0 && macLast == pad + 1);

                        if (wanted)
                        {
                            subscription.LastRequest[pad] = now;
                            Broadcast(pad);
                        }
                    }
                }
            }
        }

        //-------------------------------------------------------------------------------
        // ポート情報（12バイト）を書く処理：つながっている番号は USB・バッテリー満タン，MACは 00:00:00:00:00:番号＋1
        //-------------------------------------------------------------------------------
        private static void WritePortInfo(Span<byte> target, byte padId, bool isConnected, bool active)
        {
            target[0] = padId;

            if (!isConnected)
            {
                return;                                                     // つながっていない番号は番号以外0
            }

            target[1] = 2;                                                  // つながっている
            target[2] = 2;                                                  // ジャイロ付きの機種扱い
            target[3] = 1;                                                  // USB
            target[9] = (byte)(padId + 1);                                  // MAC（target[4..9]）の最後のバイト
            target[10] = 5;                                                 // バッテリー満タン
            target[11] = (byte)(active ? 1 : 0);
        }

        //-------------------------------------------------------------------------------
        // 指定の番号を購読中のクライアントへ入力を送る処理（stateLock を持って呼ぶ）
        //-------------------------------------------------------------------------------
        private void Broadcast(int pad)
        {
            if (!connected[pad])
            {
                return;
            }

            ExpireClients();
            var now = Environment.TickCount64;

            foreach (var (client, subscription) in clients)
            {
                if (now - subscription.LastRequest[pad] >= ClientTimeoutMilliseconds)
                {
                    continue;                                               // この番号は購読していない
                }

                packetCounters[pad]++;
                Send(BuildPadData((byte)pad, states[pad], packetCounters[pad]), client);
            }
        }

        //-------------------------------------------------------------------------------
        // 返事のない（どの番号も5秒以上購読の更新がない）クライアントを外す処理
        //-------------------------------------------------------------------------------
        private void ExpireClients()
        {
            var now = Environment.TickCount64;

            foreach (var client in clients.Where(x => x.Value.LastRequest.All(t => now - t >= ClientTimeoutMilliseconds)).Select(x => x.Key).ToList())
            {
                clients.Remove(client);
            }
        }

        //-------------------------------------------------------------------------------
        // 入力のパケット本体（84バイト）を作る処理
        //-------------------------------------------------------------------------------
        private static byte[] BuildPadData(byte padId, DsuPadState pad, uint counter)
        {
            var body = new byte[84];
            BinaryPrimitives.WriteUInt32LittleEndian(body, MessagePadData);
            WritePortInfo(body.AsSpan(4), padId, true, true);
            BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(16), counter);

            var b = pad.Buttons;
            body[20] = (byte)(Bit(b, DsuButtons.Share, 0) | Bit(b, DsuButtons.L3, 1) | Bit(b, DsuButtons.R3, 2) | Bit(b, DsuButtons.Options, 3)
                            | Bit(b, DsuButtons.Up, 4) | Bit(b, DsuButtons.Right, 5) | Bit(b, DsuButtons.Down, 6) | Bit(b, DsuButtons.Left, 7));
            body[21] = (byte)(Bit(b, DsuButtons.L2, 0) | Bit(b, DsuButtons.R2, 1) | Bit(b, DsuButtons.L1, 2) | Bit(b, DsuButtons.R1, 3)
                            | Bit(b, DsuButtons.Triangle, 4) | Bit(b, DsuButtons.Circle, 5) | Bit(b, DsuButtons.Cross, 6) | Bit(b, DsuButtons.Square, 7));
            body[22] = (byte)Bit(b, DsuButtons.Home, 0);
            body[23] = (byte)Bit(b, DsuButtons.Touch, 0);
            body[24] = StickByte(pad.LeftX);
            body[25] = StickByte(pad.LeftY);
            body[26] = StickByte(pad.RightX);
            body[27] = StickByte(pad.RightY);

            // アナログのボタン（押していれば255）：左・下・右・上・□・×・○・△・R1・L1・R2・L2
            DsuButtons[] analog = [DsuButtons.Left, DsuButtons.Down, DsuButtons.Right, DsuButtons.Up, DsuButtons.Square, DsuButtons.Cross,
                                   DsuButtons.Circle, DsuButtons.Triangle, DsuButtons.R1, DsuButtons.L1, DsuButtons.R2, DsuButtons.L2];

            for (var index = 0; index < analog.Length; index++)
            {
                body[28 + index] = (byte)((b & analog[index]) != 0 ? 255 : 0);
            }

            // タッチ2つ（6バイトずつ）は0のまま。タイムスタンプ（マイクロ秒）と加速度・ジャイロ（加速度は下向きに1G）
            BinaryPrimitives.WriteUInt64LittleEndian(body.AsSpan(52), (ulong)(Environment.TickCount64 * 1000));
            BinaryPrimitives.WriteSingleLittleEndian(body.AsSpan(68), -1.0f);            // 加速度 X・Y・Z の Z
            return body;
        }

        //-------------------------------------------------------------------------------
        // ボタンが押されていれば指定のビットを返す処理
        //-------------------------------------------------------------------------------
        private static int Bit(DsuButtons buttons, DsuButtons target, int bit)
        {
            return (buttons & target) != 0 ? 1 << bit : 0;
        }

        //-------------------------------------------------------------------------------
        // −1～1 のスティックの値を 0～255（真ん中128）へ変換する処理
        //-------------------------------------------------------------------------------
        private static byte StickByte(float value)
        {
            return (byte)Math.Clamp((int)MathF.Round(128 + value * 127), 0, 255);
        }

        //-------------------------------------------------------------------------------
        // ヘッダー（DSUS・版・長さ・CRC32・サーバーID）を付けて送る処理
        //-------------------------------------------------------------------------------
        private void Send(byte[] body, IPEndPoint remote)
        {
            var packet = new byte[16 + body.Length];
            packet[0] = (byte)'D';
            packet[1] = (byte)'S';
            packet[2] = (byte)'U';
            packet[3] = (byte)'S';
            BinaryPrimitives.WriteUInt16LittleEndian(packet.AsSpan(4), ProtocolVersion);
            BinaryPrimitives.WriteUInt16LittleEndian(packet.AsSpan(6), (ushort)body.Length);
            BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(12), serverId);
            body.CopyTo(packet, 16);
            BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(8), Crc32(packet));

            try
            {
                udp.Send(packet, packet.Length, remote);
            }
            catch
            {
                // 相手がいなくなった時などは次の購読の期限切れで外れる
            }
        }

        //-------------------------------------------------------------------------------
        // CRC32（zlib と同じ）を計算する処理
        //-------------------------------------------------------------------------------
        private static uint Crc32(byte[] data)
        {
            var crc = 0xFFFFFFFFu;

            foreach (var value in data)
            {
                crc ^= value;

                for (var bit = 0; bit < 8; bit++)
                {
                    crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320u : crc >> 1;
                }
            }

            return ~crc;
        }

        //-------------------------------------------------------------------------------
        // サーバーを止める処理
        //-------------------------------------------------------------------------------
        public void Dispose()
        {
            if (disposed)
            {
                return;
            }

            disposed = true;
            cancellation.Cancel();
            udp.Dispose();

            try
            {
                Task.WaitAll([receiveTask, sendTask], 500);
            }
            catch
            {
                // 止める途中の例外は無視する
            }

            cancellation.Dispose();
        }
    }

    //-------------------------------------------------------------------------------
    // 1つのクライアントが番号ごとに最後に購読を頼んだ時刻（Environment.TickCount64。頼んでいなければ long.MinValue）
    //-------------------------------------------------------------------------------
    internal sealed class ClientSubscription
    {
        public long[] LastRequest { get; } = [long.MinValue / 2, long.MinValue / 2, long.MinValue / 2, long.MinValue / 2];
    }

    //-------------------------------------------------------------------------------
    // DSUのボタン（名前はPlayStation式。DolphinのDSUの割り当て画面にこの名前で出る）
    //-------------------------------------------------------------------------------
    [Flags]
    internal enum DsuButtons
    {
        None = 0,
        Cross = 1 << 0,
        Circle = 1 << 1,
        Square = 1 << 2,
        Triangle = 1 << 3,
        L1 = 1 << 4,
        R1 = 1 << 5,
        L2 = 1 << 6,
        R2 = 1 << 7,
        Share = 1 << 8,
        Options = 1 << 9,
        L3 = 1 << 10,
        R3 = 1 << 11,
        Up = 1 << 12,
        Down = 1 << 13,
        Left = 1 << 14,
        Right = 1 << 15,
        Home = 1 << 16,
        Touch = 1 << 17,
    }

    //-------------------------------------------------------------------------------
    // DSUで渡す1台分の入力（スティックは −1～1。上・右が正）
    //-------------------------------------------------------------------------------
    internal readonly record struct DsuPadState(DsuButtons Buttons, float LeftX, float LeftY, float RightX, float RightY)
    {
        public static readonly DsuPadState Neutral = new(DsuButtons.None, 0, 0, 0, 0);
    }
}

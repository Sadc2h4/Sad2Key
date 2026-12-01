using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Sad2Key
{
    //-------------------------------------------------------------------------------
    // Nintendo Switch 2 Pro Controller（USB有線，VID 057E・PID 2069）を Steam なしで読む処理
    //
    // ・USBでつないだだけでは入力を送ってこない。インターフェース1（Windowsが WinUSB を自動で割り当てる）の
    //   バルクOUT 0x02 へ初期化の命令を送ると，インターフェース0（HID）からレポート0x09（64バイト）が届き始める
    // ・初期化の命令は SDL の src/joystick/hidapi/SDL_hidapi_switch2.c と同じ
    //   （ndeadly/switch2_controller_research の解析）
    // ・WinUSB は1つのプログラムしか開けないため，Steam が起動中だと開けない（エラー5）
    //-------------------------------------------------------------------------------
    internal sealed class Switch2ProController : IDisposable, IAnalogController
    {
        private const ushort NintendoVendorId = 0x057E;
        private const ushort Switch2ProProductId = 0x2069;
        private const string VidPidText = "vid_057e&pid_2069";
        private const int ReportLength = 64;
        private const int ReinitializeAfterMilliseconds = 3000;
        private static readonly Guid WinUsbInterfaceGuid = new("6F13725E-EF0E-4FD3-AE5F-B2DE989EC825"); // このコントローラーのインターフェース1

        // 初期化の命令（SDL の init_sequence → レポート形式 → プレイヤーランプ → 出力開始。バイトは写したまま）
        private static readonly byte[][] InitializeCommands =
        [
            [0x07, 0x91, 0x00, 0x01, 0x00, 0x00, 0x00, 0x00],
            [0x0c, 0x91, 0x00, 0x02, 0x00, 0x04, 0x00, 0x00, 0x27, 0x00, 0x00, 0x00],                 // 機能のマスク
            [0x11, 0x91, 0x00, 0x01, 0x00, 0x00, 0x00, 0x00],
            [0x0a, 0x91, 0x00, 0x08, 0x00, 0x14, 0x00, 0x00, 0x01, 0xff, 0xff, 0xff, 0xff, 0xff, 0xff, 0xff,
             0xff, 0x35, 0x00, 0x46, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00],                 // 振動
            [0x0c, 0x91, 0x00, 0x04, 0x00, 0x04, 0x00, 0x00, 0x27, 0x00, 0x00, 0x00],                 // 機能を有効化
            [0x01, 0x91, 0x00, 0x0c, 0x00, 0x00, 0x00, 0x00],
            [0x01, 0x91, 0x00, 0x01, 0x00, 0x00, 0x00, 0x00],
            [0x03, 0x91, 0x00, 0x0a, 0x00, 0x04, 0x00, 0x00, 0x09, 0x00, 0x00, 0x00],                 // レポート形式 0x09（Pro）
            [0x09, 0x91, 0x00, 0x07, 0x00, 0x08, 0x00, 0x00, 0x01, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00], // プレイヤーランプ 1P
            [0x03, 0x91, 0x00, 0x0d, 0x00, 0x08, 0x00, 0x00, 0x01, 0x00, 0xff, 0xff, 0xff, 0xff, 0xff, 0xff], // 出力開始（必須）
        ];

        private readonly SafeFileHandle winUsbFile;
        private readonly IntPtr winUsbHandle;
        private readonly IntPtr hidHandle;
        private readonly HashSet<string> lastInputs = [];
        private readonly StickCalibration[] calibrations = new StickCalibration[2];
        private long lastReportTicks = Environment.TickCount64;
        private bool disposed;

        public int PlayerNumber { get; }                               // 何台目か（プレイヤーランプの数）

        public string Name => PlayerNumber == 1 ? "Switch 2 Pro Controller" : $"Switch 2 Pro Controller #{PlayerNumber}";

        //-------------------------------------------------------------------------------
        // 最後に読んだスティックの傾き（−1～1。上・右が正。DSUで渡す）
        //-------------------------------------------------------------------------------
        public float LeftX { get; private set; }
        public float LeftY { get; private set; }
        public float RightX { get; private set; }
        public float RightY { get; private set; }

        //-------------------------------------------------------------------------------
        // コントローラーを開いて初期化する処理
        //-------------------------------------------------------------------------------
        private Switch2ProController(SafeFileHandle winUsbFile, IntPtr winUsbHandle, IntPtr hidHandle, int playerNumber)
        {
            this.winUsbFile = winUsbFile;
            this.winUsbHandle = winUsbHandle;
            this.hidHandle = hidHandle;
            PlayerNumber = playerNumber;
            HidApi.hid_set_nonblocking(hidHandle, 1);
            Initialize();
        }

        //-------------------------------------------------------------------------------
        // つながっている Switch 2 Pro Controller をすべて開く処理（開けなかった理由は messages へ）
        // 1台は「WinUSBの口（インターフェース1）」と「HIDの口（インターフェース0）」の2つに分かれて見える。
        // 複数台の時に別の本体どうしを組にしないよう，USBの親の機器のID（例 6&2356d3fd&0）で組み合わせる
        //-------------------------------------------------------------------------------
        public static List<Switch2ProController> Enumerate(List<string> messages)
        {
            var controllers = new List<Switch2ProController>();
            var hidPaths = EnumerateHidPaths();

            foreach (var winUsbPath in FindDevicePaths(WinUsbInterfaceGuid))
            {
                var key = DeviceKeyFromWinUsbPath(winUsbPath);
                var hidPath = hidPaths.FirstOrDefault(x => x.Key == key).Path;

                if (hidPath is null)
                {
                    messages.Add($"Switch 2 Pro Controller: HID interface was not found ({key})");
                    continue;
                }

                var controller = TryOpen(winUsbPath, hidPath, controllers.Count + 1, messages);

                if (controller is not null)
                {
                    controllers.Add(controller);
                }
            }

            return controllers;
        }

        //-------------------------------------------------------------------------------
        // 組になった2つの口を開いて初期化する処理
        //-------------------------------------------------------------------------------
        private static Switch2ProController? TryOpen(string winUsbPath, string hidPath, int playerNumber, List<string> messages)
        {
            var file = CreateFile(winUsbPath, GenericRead | GenericWrite, FileShareRead | FileShareWrite, IntPtr.Zero, OpenExisting, FileFlagOverlapped, IntPtr.Zero);

            if (file.IsInvalid)
            {
                var error = Marshal.GetLastWin32Error();
                messages.Add(error == 5
                    ? "Switch 2 Pro Controller is in use by another app. Quit Steam completely and refresh controllers."
                    : $"Switch 2 Pro Controller could not be opened (error {error})");
                file.Dispose();
                return null;
            }

            if (!WinUsb_Initialize(file, out var winUsbHandle))
            {
                messages.Add($"Switch 2 Pro Controller: WinUSB initialization failed (error {Marshal.GetLastWin32Error()})");
                file.Dispose();
                return null;
            }

            SetPipeTimeout(winUsbHandle, 0x02, 1000);
            SetPipeTimeout(winUsbHandle, 0x82, 100);
            HidApi.hid_init();
            var hidHandle = HidApi.hid_open_path(hidPath);

            if (hidHandle == IntPtr.Zero)
            {
                messages.Add("Switch 2 Pro Controller: HID interface could not be opened");
                WinUsb_Free(winUsbHandle);
                file.Dispose();
                return null;
            }

            return new Switch2ProController(file, winUsbHandle, hidHandle, playerNumber);
        }

        //-------------------------------------------------------------------------------
        // HIDの口（インターフェース0）のパスと，その本体のID を hidapi で集める処理
        //-------------------------------------------------------------------------------
        private static List<(string Key, string Path)> EnumerateHidPaths()
        {
            var result = new List<(string Key, string Path)>();
            HidApi.hid_init();
            var topPointer = HidApi.hid_enumerate(NintendoVendorId, Switch2ProProductId);
            var currentPointer = topPointer;

            try
            {
                while (currentPointer != IntPtr.Zero)
                {
                    var deviceInfo = Marshal.PtrToStructure<HidApi.HidDeviceInfo>(currentPointer);

                    if (deviceInfo.InterfaceNumber is 0 or -1 && !string.IsNullOrWhiteSpace(deviceInfo.Path))
                    {
                        result.Add((DeviceKeyFromHidPath(deviceInfo.Path), deviceInfo.Path));
                    }

                    currentPointer = deviceInfo.Next;
                }
            }
            finally
            {
                if (topPointer != IntPtr.Zero)
                {
                    HidApi.hid_free_enumeration(topPointer);
                }
            }

            return result;
        }

        //-------------------------------------------------------------------------------
        // WinUSBの口のパス（\\?\usb#vid_057e&pid_2069&mi_01#6&2356d3fd&0&0001#{...}）から本体のIDを取る処理
        // インスタンスIDの最後の「&0001」（インターフェースの番号）を除いた部分が，同じ本体で共通
        //-------------------------------------------------------------------------------
        private static string DeviceKeyFromWinUsbPath(string path)
        {
            var parts = path.Split('#');
            return parts.Length >= 3 ? TrimInterfaceSuffix(parts[2]) : path.ToLowerInvariant();
        }

        //-------------------------------------------------------------------------------
        // HIDの口のパスから本体のIDを取る処理
        // HIDの機器（HID\...\7&763804&0&0000）の親が USB の MI_00（USB\...\6&2356d3fd&0&0000）なので，親をたどる
        //-------------------------------------------------------------------------------
        private static string DeviceKeyFromHidPath(string path)
        {
            var parts = path.Split('#');

            if (parts.Length < 3)
            {
                return path.ToLowerInvariant();
            }

            var bus = parts[0][(parts[0].LastIndexOf('\\') + 1)..];             // 「\\?\hid」の「hid」
            var instanceId = $@"{bus}\{parts[1]}\{parts[2]}";

            if (CM_Locate_DevNodeW(out var node, instanceId, 0) == 0 && CM_Get_Parent(out var parent, node, 0) == 0)
            {
                var buffer = new char[512];

                if (CM_Get_Device_IDW(parent, buffer, buffer.Length, 0) == 0)
                {
                    var parentId = new string(buffer).TrimEnd('\0');
                    return TrimInterfaceSuffix(parentId[(parentId.LastIndexOf('\\') + 1)..]);
                }
            }

            return TrimInterfaceSuffix(parts[2]);
        }

        //-------------------------------------------------------------------------------
        // インスタンスIDの最後の「&xxxx」を除いて小文字にする処理
        //-------------------------------------------------------------------------------
        private static string TrimInterfaceSuffix(string instance)
        {
            var lastAmpersand = instance.LastIndexOf('&');
            return (lastAmpersand > 0 ? instance[..lastAmpersand] : instance).ToLowerInvariant();
        }

        //-------------------------------------------------------------------------------
        // 初期化の命令を順に送り，スティックの補正値を読む処理
        //-------------------------------------------------------------------------------
        private void Initialize()
        {
            foreach (var command in InitializeCommands)
            {
                if (command[0] == 0x09)
                {
                    var led = (byte[])command.Clone();
                    led[8] = (byte)((1 << Math.Clamp(PlayerNumber, 1, 4)) - 1);   // プレイヤーランプ：1台目 0x1，2台目 0x3，3台目 0x7，4台目 0xF
                    SendCommand(led);
                    continue;
                }

                SendCommand(command);
            }

            // 左・右スティック：工場で測った値（ブロックの +0x28），本体で測り直した値（先頭が b2 a1 の時，+2 から）
            (uint factory, uint user)[] addresses = [(0x13080, 0x1FC040), (0x130C0, 0x1FC080)];

            for (var index = 0; index < 2; index++)
            {
                var calibration = StickCalibration.Default;
                var block = ReadFlash(addresses[index].factory);

                if (block is not null && StickCalibration.TryParse(block.AsSpan(0x28, 9), out var factory))
                {
                    calibration = factory;
                }

                block = ReadFlash(addresses[index].user);

                if (block is not null && block[0] == 0xB2 && block[1] == 0xA1 && StickCalibration.TryParse(block.AsSpan(2, 9), out var user))
                {
                    calibration = user;
                }

                calibrations[index] = calibration;
            }

            lastReportTicks = Environment.TickCount64;
        }

        //-------------------------------------------------------------------------------
        // フラッシュの0x40バイトを読む処理（返事の 0x10 から）
        //-------------------------------------------------------------------------------
        private byte[]? ReadFlash(uint address)
        {
            byte[] command = [0x02, 0x91, 0x00, 0x01, 0x00, 0x08, 0x00, 0x00, 0x40, 0x00, 0x00, 0x00,
                              (byte)address, (byte)(address >> 8), (byte)(address >> 16), (byte)(address >> 24)];
            var reply = SendCommand(command);
            return reply.Length >= 0x50 ? reply[0x10..0x50] : null;
        }

        //-------------------------------------------------------------------------------
        // バルクOUTへ命令を送り，返事を読む処理
        // 返事は64バイトずつに分かれて届く（フラッシュの読み出しは64＋16）。短い塊が来るまで読まないと，
        // 残りを次の命令の返事として読んでしまう
        //-------------------------------------------------------------------------------
        private byte[] SendCommand(byte[] command)
        {
            if (!WinUsb_WritePipe(winUsbHandle, 0x02, command, (uint)command.Length, out _, IntPtr.Zero))
            {
                return [];
            }

            var reply = new List<byte>();
            var buffer = new byte[64];

            for (var index = 0; index < 4; index++)
            {
                if (!WinUsb_ReadPipe(winUsbHandle, 0x82, buffer, (uint)buffer.Length, out var length, IntPtr.Zero))
                {
                    break;
                }

                reply.AddRange(buffer.Take((int)length));

                if (length < buffer.Length)
                {
                    break;
                }
            }

            return [.. reply];
        }

        //-------------------------------------------------------------------------------
        // HIDレポートから押下中の入力名を取得する処理（読めない時は前の入力のまま。抜けたら false）
        //-------------------------------------------------------------------------------
        public bool TryGetPressedInputs(out HashSet<string> inputs, int timeoutMilliseconds = 1)
        {
            inputs = [];
            var report = new byte[ReportLength];
            var readLength = HidApi.hid_read_timeout(hidHandle, report, new UIntPtr(ReportLength), timeoutMilliseconds);

            if (readLength < 0)
            {
                return false;                                               // 抜けた
            }

            readLength = DrainToLatest(hidHandle, report, readLength, 0x09);

            if (readLength == 0 || report[0] != 0x09 || readLength < 12)
            {
                if (Environment.TickCount64 - lastReportTicks > ReinitializeAfterMilliseconds)
                {
                    Initialize();                                           // 入力が止まった（スリープ明けなど）：初期化をやり直す
                }

                inputs = lastInputs.ToHashSet();
                return true;
            }

            lastReportTicks = Environment.TickCount64;
            AddButtonInputs(inputs, report);
            AddStickInputs(inputs, report);
            AddJoyToKeyCompatibleInputs(inputs);
            lastInputs.Clear();

            foreach (var inputName in inputs)
            {
                lastInputs.Add(inputName);
            }

            return true;
        }

        //-------------------------------------------------------------------------------
        // 溜まっているレポートを読み捨てて，いちばん新しい入力のレポートを report へ入れる処理
        // （読む方が遅れると古い入力から順に処理して遅れが積み上がる。2台以上の時に目立った）
        //-------------------------------------------------------------------------------
        internal static int DrainToLatest(IntPtr handle, byte[] report, int readLength, params byte[] inputReportIds)
        {
            if (readLength <= 0)
            {
                return readLength;
            }

            var newer = new byte[report.Length];

            for (var count = 0; count < 64; count++)
            {
                var length = HidApi.hid_read_timeout(handle, newer, new UIntPtr((uint)newer.Length), 0);

                if (length <= 0)
                {
                    break;
                }

                if (Array.IndexOf(inputReportIds, newer[0]) >= 0)
                {
                    Array.Copy(newer, report, newer.Length);
                    readLength = length;
                }
            }

            return readLength;
        }

        //-------------------------------------------------------------------------------
        // レポート0x09のボタン情報を入力名へ変換する処理（入力名は Switch HID の Pro Controller と同じ）
        // report[3]：B A Y X R ZR + Rスティック，report[4]：下 右 左 上 L ZL − Lスティック，report[5]：HOME キャプチャ GR GL C
        //-------------------------------------------------------------------------------
        private static void AddButtonInputs(HashSet<string> inputs, byte[] report)
        {
            AddInput(inputs, "SwitchB", (report[3] & 0x01) != 0);
            AddInput(inputs, "SwitchA", (report[3] & 0x02) != 0);
            AddInput(inputs, "SwitchY", (report[3] & 0x04) != 0);
            AddInput(inputs, "SwitchX", (report[3] & 0x08) != 0);
            AddInput(inputs, "SwitchR", (report[3] & 0x10) != 0);
            AddInput(inputs, "SwitchZR", (report[3] & 0x20) != 0);
            AddInput(inputs, "SwitchPlus", (report[3] & 0x40) != 0);
            AddInput(inputs, "SwitchRightStick", (report[3] & 0x80) != 0);
            AddInput(inputs, "SwitchDPadDown", (report[4] & 0x01) != 0);
            AddInput(inputs, "SwitchDPadRight", (report[4] & 0x02) != 0);
            AddInput(inputs, "SwitchDPadLeft", (report[4] & 0x04) != 0);
            AddInput(inputs, "SwitchDPadUp", (report[4] & 0x08) != 0);
            AddInput(inputs, "SwitchL", (report[4] & 0x10) != 0);
            AddInput(inputs, "SwitchZL", (report[4] & 0x20) != 0);
            AddInput(inputs, "SwitchMinus", (report[4] & 0x40) != 0);
            AddInput(inputs, "SwitchStick", (report[4] & 0x80) != 0);
            AddInput(inputs, "SwitchHome", (report[5] & 0x01) != 0);
            AddInput(inputs, "SwitchCapture", (report[5] & 0x02) != 0);
            AddInput(inputs, "SwitchGR", (report[5] & 0x04) != 0);
            AddInput(inputs, "SwitchGL", (report[5] & 0x08) != 0);
            AddInput(inputs, "SwitchC", (report[5] & 0x10) != 0);
        }

        //-------------------------------------------------------------------------------
        // スティックの傾きを求め，倒した向きを入力名にする処理（12ビットずつ詰めてある）
        //-------------------------------------------------------------------------------
        private void AddStickInputs(HashSet<string> inputs, byte[] report)
        {
            (LeftX, LeftY) = ReadStick(report, 6, calibrations[0]);
            (RightX, RightY) = ReadStick(report, 9, calibrations[1]);
            AddDirectionInputs(inputs, LeftX, LeftY, "SwitchAxis");
            AddDirectionInputs(inputs, RightX, RightY, "SwitchRightAxis");
        }

        //-------------------------------------------------------------------------------
        // 1本のスティックの傾き（−1～1）を求める処理
        //-------------------------------------------------------------------------------
        private static (float X, float Y) ReadStick(byte[] report, int offset, StickCalibration calibration)
        {
            var x = report[offset] | ((report[offset + 1] & 0x0F) << 8);
            var y = (report[offset + 1] >> 4) | (report[offset + 2] << 4);
            return (calibration.NormalizeX(x), calibration.NormalizeY(y));
        }

        //-------------------------------------------------------------------------------
        // 傾きが半分を超えた向きを入力名にする処理（キー変換用。Switch HID と同じ名前）
        //-------------------------------------------------------------------------------
        private static void AddDirectionInputs(HashSet<string> inputs, float x, float y, string prefix)
        {
            AddInput(inputs, $"{prefix}Left", x < -0.5f);
            AddInput(inputs, $"{prefix}Right", x > 0.5f);
            AddInput(inputs, $"{prefix}Down", y < -0.5f);
            AddInput(inputs, $"{prefix}Up", y > 0.5f);
        }

        //-------------------------------------------------------------------------------
        // JoyToKey互換のボタン番号とPOV名を追加する処理（Pro Controller と同じ番号）
        //-------------------------------------------------------------------------------
        private static void AddJoyToKeyCompatibleInputs(HashSet<string> inputs)
        {
            (string Source, string Alias)[] aliases =
            [
                ("SwitchB", "Button01"), ("SwitchA", "Button02"), ("SwitchY", "Button03"), ("SwitchX", "Button04"),
                ("SwitchL", "Button05"), ("SwitchR", "Button06"), ("SwitchZL", "Button07"), ("SwitchZR", "Button08"),
                ("SwitchMinus", "Button09"), ("SwitchPlus", "Button10"), ("SwitchStick", "Button11"), ("SwitchRightStick", "Button12"),
                ("SwitchHome", "Button13"), ("SwitchCapture", "Button14"), ("SwitchGL", "Button15"), ("SwitchGR", "Button16"),
                ("SwitchC", "Button17"),
                ("SwitchDPadUp", "PovUp"), ("SwitchDPadRight", "PovRight"), ("SwitchDPadDown", "PovDown"), ("SwitchDPadLeft", "PovLeft"),
            ];

            foreach (var (source, alias) in aliases)
            {
                if (inputs.Contains(source))
                {
                    inputs.Add(alias);
                }
            }
        }

        //-------------------------------------------------------------------------------
        // 条件成立時に入力名を追加する処理
        //-------------------------------------------------------------------------------
        private static void AddInput(HashSet<string> inputs, string inputName, bool isPressed)
        {
            if (isPressed)
            {
                inputs.Add(inputName);
            }
        }

        //-------------------------------------------------------------------------------
        // 指定のデバイスインターフェースGUIDで，このコントローラーのパスをすべて集める処理
        //-------------------------------------------------------------------------------
        private static List<string> FindDevicePaths(Guid interfaceGuid)
        {
            var paths = new List<string>();
            var guid = interfaceGuid;
            var infoSet = SetupDiGetClassDevs(ref guid, IntPtr.Zero, IntPtr.Zero, DigcfPresent | DigcfDeviceInterface);

            if (infoSet == IntPtr.Zero || infoSet == new IntPtr(-1))
            {
                return paths;
            }

            try
            {
                for (uint index = 0; ; index++)
                {
                    var interfaceData = new SpDeviceInterfaceData { CbSize = Marshal.SizeOf<SpDeviceInterfaceData>() };

                    if (!SetupDiEnumDeviceInterfaces(infoSet, IntPtr.Zero, ref guid, index, ref interfaceData))
                    {
                        return paths;
                    }

                    SetupDiGetDeviceInterfaceDetail(infoSet, ref interfaceData, IntPtr.Zero, 0, out var requiredSize, IntPtr.Zero);
                    var detail = Marshal.AllocHGlobal((int)requiredSize);

                    try
                    {
                        Marshal.WriteInt32(detail, IntPtr.Size == 8 ? 8 : 6);   // SP_DEVICE_INTERFACE_DETAIL_DATA_W の cbSize

                        if (SetupDiGetDeviceInterfaceDetail(infoSet, ref interfaceData, detail, requiredSize, out _, IntPtr.Zero))
                        {
                            var path = Marshal.PtrToStringUni(detail + 4);

                            if (path is not null && path.Contains(VidPidText, StringComparison.OrdinalIgnoreCase))
                            {
                                paths.Add(path);
                            }
                        }
                    }
                    finally
                    {
                        Marshal.FreeHGlobal(detail);
                    }
                }
            }
            finally
            {
                SetupDiDestroyDeviceInfoList(infoSet);
            }
        }

        //-------------------------------------------------------------------------------
        // パイプの待ち時間を設定する処理
        //-------------------------------------------------------------------------------
        private static void SetPipeTimeout(IntPtr handle, byte pipe, uint milliseconds)
        {
            WinUsb_SetPipePolicy(handle, pipe, PipeTransferTimeout, 4, ref milliseconds);
        }

        //-------------------------------------------------------------------------------
        // コントローラーを閉じる処理
        //-------------------------------------------------------------------------------
        public void Dispose()
        {
            if (disposed)
            {
                return;
            }

            disposed = true;
            HidApi.hid_close(hidHandle);
            WinUsb_Free(winUsbHandle);
            winUsbFile.Dispose();
        }

        //-------------------------------------------------------------------------------
        // スティックの補正値（真ん中と，正・負それぞれの幅）
        //-------------------------------------------------------------------------------
        private readonly record struct StickCalibration(int CenterX, int CenterY, int PlusX, int PlusY, int MinusX, int MinusY)
        {
            public static readonly StickCalibration Default = new(2048, 2048, 1400, 1400, 1400, 1400);

            //-------------------------------------------------------------------------------
            // 9バイト（12ビット×6：真ん中X・Y，正の幅X・Y，負の幅X・Y）を読む処理
            //-------------------------------------------------------------------------------
            public static bool TryParse(ReadOnlySpan<byte> data, out StickCalibration calibration)
            {
                calibration = new StickCalibration(
                    data[0] | ((data[1] & 0x0F) << 8), (data[1] >> 4) | (data[2] << 4),
                    data[3] | ((data[4] & 0x0F) << 8), (data[4] >> 4) | (data[5] << 4),
                    data[6] | ((data[7] & 0x0F) << 8), (data[7] >> 4) | (data[8] << 4));
                return calibration.CenterX is > 1000 and < 3100 && calibration.CenterY is > 1000 and < 3100
                    && calibration.PlusX > 300 && calibration.PlusY > 300 && calibration.MinusX > 300 && calibration.MinusY > 300;
            }

            public float NormalizeX(int raw) => Normalize(raw, CenterX, PlusX, MinusX);

            public float NormalizeY(int raw) => Normalize(raw, CenterY, PlusY, MinusY);

            private static float Normalize(int raw, int center, int plus, int minus) => StickMath.Normalize(raw, center, plus, minus);
        }

        // ---- Windows API（SetupAPI・WinUSB） ----
        private const uint GenericRead = 0x80000000;
        private const uint GenericWrite = 0x40000000;
        private const uint FileShareRead = 0x1;
        private const uint FileShareWrite = 0x2;
        private const uint OpenExisting = 3;
        private const uint FileFlagOverlapped = 0x40000000;
        private const uint DigcfPresent = 0x02;
        private const uint DigcfDeviceInterface = 0x10;
        private const uint PipeTransferTimeout = 0x03;

        [StructLayout(LayoutKind.Sequential)]
        private struct SpDeviceInterfaceData
        {
            public int CbSize;
            public Guid InterfaceClassGuid;
            public int Flags;
            public IntPtr Reserved;
        }

        [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode, EntryPoint = "SetupDiGetClassDevsW")]
        private static extern IntPtr SetupDiGetClassDevs(ref Guid classGuid, IntPtr enumerator, IntPtr hwndParent, uint flags);

        [DllImport("setupapi.dll", SetLastError = true)]
        private static extern bool SetupDiEnumDeviceInterfaces(IntPtr infoSet, IntPtr deviceInfoData, ref Guid interfaceGuid, uint memberIndex, ref SpDeviceInterfaceData interfaceData);

        [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode, EntryPoint = "SetupDiGetDeviceInterfaceDetailW")]
        private static extern bool SetupDiGetDeviceInterfaceDetail(IntPtr infoSet, ref SpDeviceInterfaceData interfaceData, IntPtr detail, uint detailSize, out uint requiredSize, IntPtr deviceInfoData);

        [DllImport("setupapi.dll", SetLastError = true)]
        private static extern bool SetupDiDestroyDeviceInfoList(IntPtr infoSet);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode, EntryPoint = "CreateFileW")]
        private static extern SafeFileHandle CreateFile(string fileName, uint access, uint share, IntPtr security, uint creation, uint flags, IntPtr template);

        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
        private static extern int CM_Locate_DevNodeW(out uint devInst, string deviceId, int flags);

        [DllImport("cfgmgr32.dll")]
        private static extern int CM_Get_Parent(out uint parent, uint devInst, int flags);

        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
        private static extern int CM_Get_Device_IDW(uint devInst, char[] buffer, int length, int flags);

        [DllImport("winusb.dll", SetLastError = true)]
        private static extern bool WinUsb_Initialize(SafeFileHandle deviceHandle, out IntPtr interfaceHandle);

        [DllImport("winusb.dll", SetLastError = true)]
        private static extern bool WinUsb_Free(IntPtr interfaceHandle);

        [DllImport("winusb.dll", SetLastError = true)]
        private static extern bool WinUsb_WritePipe(IntPtr interfaceHandle, byte pipeId, byte[] buffer, uint length, out uint transferred, IntPtr overlapped);

        [DllImport("winusb.dll", SetLastError = true)]
        private static extern bool WinUsb_ReadPipe(IntPtr interfaceHandle, byte pipeId, byte[] buffer, uint length, out uint transferred, IntPtr overlapped);

        [DllImport("winusb.dll", SetLastError = true)]
        private static extern bool WinUsb_SetPipePolicy(IntPtr interfaceHandle, byte pipeId, uint policyType, uint valueLength, ref uint value);
    }
}

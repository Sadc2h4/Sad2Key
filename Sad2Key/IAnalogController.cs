namespace Sad2Key
{
    //-------------------------------------------------------------------------------
    // スティックの傾きを返せるコントローラー（DSUでアナログのまま渡す）
    // 値は −1～1。上・右が正
    //-------------------------------------------------------------------------------
    internal interface IAnalogController
    {
        float LeftX { get; }
        float LeftY { get; }
        float RightX { get; }
        float RightY { get; }
    }

    //-------------------------------------------------------------------------------
    // 12ビットのスティックの生の値を −1～1 にする共通処理
    //-------------------------------------------------------------------------------
    internal static class StickMath
    {
        public const float DeadZone = 0.08f;

        //-------------------------------------------------------------------------------
        // 生の値を真ん中と正・負の幅で −1～1 にし，真ん中の遊び（DeadZone）を除く処理
        //-------------------------------------------------------------------------------
        public static float Normalize(int raw, int center, int plus, int minus)
        {
            var value = Math.Clamp((raw - center) / (float)(raw >= center ? plus : minus), -1f, 1f);

            if (MathF.Abs(value) < DeadZone)
            {
                return 0f;
            }

            return (value - DeadZone * MathF.Sign(value)) / (1f - DeadZone);
        }
    }
}

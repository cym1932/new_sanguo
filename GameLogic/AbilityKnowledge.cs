using System;

namespace NewSanguo.GameLogic
{
    /// <summary>
    /// 玩家对某武将某项能力（默认 0-100）的认知：一个区间 [Low, High] 加一个置信度。
    /// 这是“玩家视角”的数据，与武将的真实数值无关；真实值可能在区间内，也可能在区间外。
    /// </summary>
    public readonly struct AbilityEstimate
    {
        /// <summary>区间下界（含）。</summary>
        public int Low { get; }

        /// <summary>区间上界（含）。</summary>
        public int High { get; }

        /// <summary>置信度，取值范围 (0, 1)：真实值落在 [Low, High] 内的可能性。</summary>
        public double Confidence { get; }

        /// <summary>区间宽度。</summary>
        public int Width => High - Low;

        /// <summary>区间中点，用作“当前估计值”。</summary>
        public int Center => (Low + High) / 2;

        public AbilityEstimate(int low, int high, double confidence)
        {
            if (high < low)
            {
                int t = low;
                low = high;
                high = t;
            }
            Low = low;
            High = high;
            Confidence = confidence;
        }

        /// <summary>刚获得武将时的默认认知：区间很宽、置信度很低。</summary>
        public static AbilityEstimate Unknown(int low = 25, int high = 75, double confidence = 0.5)
            => new AbilityEstimate(low, high, confidence);

        /// <summary>形如 "60（50%：25~75）"，可直接用于界面显示。</summary>
        public string ToDisplay() => $"{Center}（{Confidence:P0}：{Low}~{High}）";

        public override string ToString() => $"[{Low}, {High}] {Confidence:P0}";
    }

    /// <summary>
    /// 认知更新的可调参数。默认值针对 0-100 的能力值区间调好，可按手感微调。
    /// </summary>
    public sealed class KnowledgeTuning
    {
        /// <summary>置信度上限。留一点余量，不做到 100%，避免“绝对确定”。</summary>
        public double MaxConfidence { get; init; } = 0.99;

        /// <summary>单位任务强度带来的信息增益。强度 1.0 的任务大约带来 0.35 的增益。</summary>
        public double BaseGain { get; init; } = 0.35;

        /// <summary>单次任务的信息增益上限，避免一次任务就把区间压到底。</summary>
        public double MaxGainPerTask { get; init; } = 0.75;

        /// <summary>每次把多少比例的增益用于收窄区间（0=完全不收窄，1=完全收窄）。</summary>
        public double ShrinkRate { get; init; } = 0.9;

        /// <summary>每次把多少比例的增益用于把区间中点拉向真实值（越大越“一点就透”）。</summary>
        public double RecenterWeight { get; init; } = 0.9;

        /// <summary>遇到“真实值在区间外”时对置信度增益的折扣强度。0=不折扣。</summary>
        public double SurprisePenalty { get; init; } = 0.5;

        /// <summary>
        /// 真实值落在区间外时的重摆位置：0.7 表示把区间整体挪到“真实值距中点 0.7 倍半宽”处，
        /// 即真实值回到区间内、并靠近外侧。0 表示关闭该重摆，只靠 RecenterWeight 慢慢靠拢。
        /// </summary>
        public double SurprisePlacement { get; init; } = 0.7;

        /// <summary>区间宽度下限（能力点半宽可到 MinWidth/2）。已知得再清楚也保留一点不确定性。</summary>
        public int MinWidth { get; init; } = 2;

        /// <summary>能力值取值范围。</summary>
        public int AbilityMin { get; init; } = 0;
        public int AbilityMax { get; init; } = 100;

        public static KnowledgeTuning Default { get; } = new KnowledgeTuning();
    }

    /// <summary>一次认知更新的完整结果，便于界面提示或战斗日志。</summary>
    public readonly struct KnowledgeUpdateResult
    {
        /// <summary>更新前的认知。</summary>
        public AbilityEstimate Before { get; }

        /// <summary>更新后的认知。</summary>
        public AbilityEstimate After { get; }

        /// <summary>本次任务提供的原始信息增益 g（0~1），只与任务强度有关。</summary>
        public double InformationGain { get; }

        /// <summary>实际落到置信度上的增量（已经过“意外折扣”）。</summary>
        public double ConfidenceGain { get; }

        /// <summary>意外程度，以当前半宽为单位；0 表示真实值在区间内。</summary>
        public double Surprise { get; }

        public KnowledgeUpdateResult(
            AbilityEstimate before,
            AbilityEstimate after,
            double informationGain,
            double confidenceGain,
            double surprise)
        {
            Before = before;
            After = after;
            InformationGain = informationGain;
            ConfidenceGain = confidenceGain;
            Surprise = surprise;
        }
    }

    /// <summary>
    /// 武将能力认知模型。
    ///
    /// 核心思想：
    ///   1) 任务强度 t（0~1）决定“这次能学到多少”，g = BaseGain * t（上限 MaxGainPerTask）。
    ///   2) 置信度按“补集等比衰减”更新：conf' = conf + (1 - conf) * g。
    ///      即每次任务消除剩余不确定性的 g 比例，因此置信度单调上升并渐近于上限。
    ///   3) 区间同时做两件事：
    ///      - 收窄：半宽 h' = h * (1 - ShrinkRate * g)，并保留最小宽度下限；
    ///      - 向真实值靠拢：中点 m' = m + (真实值 - m) * RecenterWeight * g。
    ///   4) 若更新后真实值仍落在区间外（认知被“打脸”），把区间整体重摆：
    ///      让真实值回到区间内、距中点 SurprisePlacement 倍半宽处。
    ///      不做重摆的话，偏差与半宽等比例缩小，真实值会长期停在区间外而置信度却很高。
    ///   5) 同样在“打脸”时，置信度增量按 1/(1 + SurprisePenalty * 意外程度) 打折，
    ///      避免“越是看错越自信”；置信度仍然只升不降。
    ///   6) 不变量：区间宽度只减不增、置信度只升不降、上下界始终在 [AbilityMin, AbilityMax] 内。
    /// </summary>
    public static class AbilityKnowledgeModel
    {
        /// <summary>
        /// 主干函数：输入当前认知、真实值、任务强度，输出更新后的认知。
        /// </summary>
        /// <param name="current">更新前的 (下界, 上界, 置信度)。</param>
        /// <param name="trueValue">该武将该项能力的真实数值（玩家不可见）。</param>
        /// <param name="taskIntensity">任务强度，0~1；越复杂越难取值越大。超出范围会被截断。</param>
        /// <param name="tuning">可调参数，null 表示使用默认值。</param>
        public static KnowledgeUpdateResult Update(
            AbilityEstimate current,
            int trueValue,
            double taskIntensity,
            KnowledgeTuning tuning = null)
        {
            tuning ??= KnowledgeTuning.Default;

            double t = Clamp(taskIntensity, 0.0, 1.0);
            double gain = Clamp(tuning.BaseGain * t, 0.0, tuning.MaxGainPerTask);

            double center = (current.Low + current.High) / 2.0;
            double half = current.Width / 2.0;

            // 真实值相对当前中点的偏差
            double error = trueValue - center;

            // 意外程度：真实值超出区间多远，以半宽为单位（区间无宽度时按“完全意外”处理）
            double outside = Math.Max(0.0, Math.Abs(error) - half);
            double surprise = half <= 1e-6
                ? (outside > 0 ? 3.0 : 0.0)
                : outside / half;
            surprise = Math.Min(surprise, 3.0);

            // 置信度：按剩余不确定性等比上升；遇到意外时打折，但绝不下降
            double effectiveGain = gain / (1.0 + tuning.SurprisePenalty * surprise);
            double newConfidence = current.Confidence + (1.0 - current.Confidence) * effectiveGain;
            newConfidence = Math.Min(newConfidence, tuning.MaxConfidence);
            newConfidence = Math.Max(newConfidence, current.Confidence);

            // 区间：先向真实值靠拢，再收窄
            double newCenter = center + error * tuning.RecenterWeight * gain;
            double newHalf = half * (1.0 - tuning.ShrinkRate * gain);
            // 宽度下限不能把已经更窄的区间重新撑大（保证“宽度只减不增”）
            newHalf = Math.Max(newHalf, Math.Min(half, tuning.MinWidth / 2.0));

            // 若真实值仍落在区间外（认知被“打脸”），把区间整体重摆到真实值附近：
            // 让真实值回到区间内、距中点 SurprisePlacement 倍半宽处。
            // 不做重摆的话，偏差与半宽等比例缩小，真实值会长期停在区间外而置信度却很高。
            if (tuning.SurprisePlacement > 0 && Math.Abs(trueValue - newCenter) > newHalf)
            {
                double dir = trueValue > newCenter ? 1.0 : -1.0;
                newCenter = trueValue - dir * tuning.SurprisePlacement * newHalf;
            }

            int newLow = Round(newCenter - newHalf);
            int newHigh = Round(newCenter + newHalf);

            newLow = ClampInt(newLow, tuning.AbilityMin, tuning.AbilityMax);
            newHigh = ClampInt(newHigh, tuning.AbilityMin, tuning.AbilityMax);
            if (newHigh < newLow) newHigh = newLow;

            var after = new AbilityEstimate(newLow, newHigh, newConfidence);

            return new KnowledgeUpdateResult(
                before: current,
                after: after,
                informationGain: gain,
                confidenceGain: after.Confidence - current.Confidence,
                surprise: surprise);
        }

        /// <summary>
        /// 便捷重载：参数顺序与策划案写法一致（上界, 下界, 置信度, 真实值, 任务强度）。
        /// 注意第一个参数是上界、第二个是下界。
        /// </summary>
        public static KnowledgeUpdateResult UpdateByBounds(
            int upperBound,
            int lowerBound,
            double confidence,
            int trueValue,
            double taskIntensity,
            KnowledgeTuning tuning = null)
        {
            return Update(new AbilityEstimate(lowerBound, upperBound, confidence), trueValue, taskIntensity, tuning);
        }

        private static double Clamp(double v, double min, double max) => v < min ? min : (v > max ? max : v);

        private static int ClampInt(int v, int min, int max) => v < min ? min : (v > max ? max : v);

        private static int Round(double v) => (int)Math.Round(v, MidpointRounding.AwayFromZero);
    }

    /// <summary>
    /// 任务强度 t（0~1）的参考取值。策划可直接给数字，也可用这里的档位。
    /// </summary>
    public static class TaskIntensity
    {
        /// <summary>训练、巡逻之类的例行任务。</summary>
        public const double Trivial = 0.15;

        /// <summary>普通的内政、剿匪。</summary>
        public const double Easy = 0.30;

        /// <summary>常规战斗、攻城。</summary>
        public const double Normal = 0.50;

        /// <summary>关键战役、以少打多。</summary>
        public const double Hard = 0.75;

        /// <summary>孤城死守、决定国运的大战。</summary>
        public const double Extreme = 1.00;

        /// <summary>把 1~5 星的难度映射到 0~1。</summary>
        public static double FromStars(int stars)
        {
            int s = stars < 1 ? 1 : (stars > 5 ? 5 : stars);
            return 0.15 + (s - 1) * 0.2125; // 1★→0.15, 5★→1.0
        }
    }
}

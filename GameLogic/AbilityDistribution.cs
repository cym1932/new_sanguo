using System;

namespace NewSanguo.GameLogic
{
    /// <summary>
    /// 玩家对某武将某项能力的信念：后验正态分布 N(Mean, Variance)，以及累计任务强度 T。
    /// 真实值不在此结构中；它只通过“观察”影响分布。
    /// </summary>
    public readonly struct AbilityBelief
    {
        public double Mean { get; }
        public double Variance { get; }

        /// <summary>累计任务强度 T = Σt。置信度由它决定。</summary>
        public double Intensity { get; }

        /// <summary>
        /// 歪斜程度：区间外剩余不确定性中，落在“下界之下”的比例。
        /// 0.5 为对称；0.6 表示 50% 区间是“下方 30%、上方 20%”。
        /// 每个武将、每项能力可以各自取值，创建时由外部传入。
        /// </summary>
        public double Skew { get; }

        public double Sd => Math.Sqrt(Variance);

        /// <summary>未指定歪斜程度时的默认值。</summary>
        public const double DefaultSkew = 0.6;

        public AbilityBelief(double mean, double variance, double intensity, double skew = DefaultSkew)
        {
            Mean = mean;
            Variance = variance > 0 ? variance : 1e-9;
            Intensity = intensity < 0 ? 0 : intensity;
            // 夹到安全区间，避免某一侧尾部概率为 0 导致分位数取到无穷
            Skew = skew < 0.01 ? 0.01 : (skew > 0.99 ? 0.99 : skew);
        }
    }

    /// <summary>可调参数。</summary>
    public sealed class BeliefTuning
    {
        /// <summary>先验均值。</summary>
        public double PriorMean { get; init; } = 50;

        /// <summary>先验标准差。25 时 ±25 是 68.3% 区间；若希望 ±25 对应 50%，应取约 37.06。</summary>
        public double PriorSd { get; init; } = 25;

        /// <summary>
        /// 固定观测噪声。仅当 <see cref="ObservationSdRatio"/> ≤ 0 时使用。
        /// </summary>
        public double ObservationSd { get; init; } = 10;

        /// <summary>
        /// 观测噪声与当前 σ 的比例：σ_obs = ratio · σ。≤0 表示改用固定 <see cref="ObservationSd"/>。
        /// 含义是“越确定，每次试炼越能看出细节”，前期学得快。
        /// </summary>
        public double ObservationSdRatio { get; init; } = 0.8;

        /// <summary>
        /// 观测噪声下限：σ_obs = max(ratio·σ, min)。
        /// 没有下限时 σ 会指数衰减到 0（等于直接看穿真实值）；触到下限后 σ 回落成 1/√n 的缓慢收缩。
        /// </summary>
        public double MinObservationSd { get; init; } = 3;

        /// <summary>置信度公式的底数：p = 1 - Base^(T + T0)。</summary>
        public double DoubtDecayBase { get; init; } = 0.8;

        /// <summary>
        /// T 的初值偏移 T0，用来决定“一次任务都没做”时的置信度。
        /// 默认 ln(0.5)/ln(0.8) ≈ 3.1063，即 T=0 时置信度恰为 50%。
        /// 取 0 则 T=0 时为 0%。
        /// </summary>
        public double InitialIntensityOffset { get; init; } = 3.10628;

        /// <summary>
        /// 置信度上限。到达后不再增长（几何公式本身只渐近于 1，这里硬性封顶）。
        /// 0.95 之后区间宽度只随 σ 收缩而变窄，不再被置信水平放大。
        /// </summary>
        public double MaxConfidence { get; init; } = 0.95;

        /// <summary>
        /// 创建信念时的默认歪斜程度（剩余不确定性中落在“下界之下”的比例）。
        /// 0.5 = 对称；0.6 时，50% 置信区间为“下方 30%、上方 20%”。
        /// 每名武将、每项能力可以各自不同，用 <c>Create(tuning, skew)</c> 传入；
        /// 不传则用这里的值。
        /// </summary>
        public double Skew { get; init; } = AbilityBelief.DefaultSkew;

        public int AbilityMin { get; init; } = 0;
        public int AbilityMax { get; init; } = 100;

        public static BeliefTuning Default { get; } = new BeliefTuning();
    }

    /// <summary>一次观察的更新结果。</summary>
    public readonly struct BeliefUpdateResult
    {
        public AbilityBelief Before { get; }
        public AbilityBelief After { get; }
        public double KalmanGain { get; }

        public BeliefUpdateResult(AbilityBelief before, AbilityBelief after, double gain)
        {
            Before = before;
            After = after;
            KalmanGain = gain;
        }
    }

    /// <summary>
    /// 正态信念 + 贝叶斯更新 + “按累计强度给置信度” + 不对称可信区间。
    ///
    /// 1) 后验：θ ~ N(μ, σ²)，一次强度 t 的观察等价于 t 次 y = v + N(0, σ_obs²) 取样：
    ///    τ′ = 1/σ² + t/σ_obs²,  μ′ = (μ/σ² + t·v/σ_obs²)/τ′,  σ′² = 1/τ′
    ///    观测噪声随当前置信程度走：σ_obs = max(ratio·σ, min)，默认 ratio=0.8、min=3。
    ///    前期 σ 大 → 学得快；触到下限后 σ 回落为 1/√n，不会塌成“直接看穿”。
    /// 2) 置信度：p(T) = 1 - 0.8^(T + T0)，T = Σt，纯几何、无线性保底。
    ///    T0 默认 3.1063 使开局为 50%；到 MaxConfidence（默认 0.95）后不再增长。
    /// 3) 区间：取后验 N(μ′, σ′²) 的 p(T) 水平可信区间，左右不对称：
    ///    低于下界的概率 a = (1-p)·Skew，高于上界的概率 b = (1-p)·(1-Skew)，
    ///    L = μ′ + σ′·Φ⁻¹(a),  U = μ′ + σ′·Φ⁻¹(1-b)。
    ///    区间中点因此偏离 μ′，玩家无法靠“取中点”反推真实均值。
    /// </summary>
    public static class AbilityBeliefModel
    {
        /// <summary>开局信念：T=0，先验正态；歪斜程度取参数里的默认值。</summary>
        public static AbilityBelief Create(BeliefTuning tuning = null)
        {
            tuning ??= BeliefTuning.Default;
            return Create(tuning, tuning.Skew);
        }

        /// <summary>
        /// 开局信念，并指定这名武将、这项能力的歪斜程度（可由外部数据传入）。
        /// </summary>
        public static AbilityBelief Create(BeliefTuning tuning, double skew)
        {
            tuning ??= BeliefTuning.Default;
            return new AbilityBelief(tuning.PriorMean, tuning.PriorSd * tuning.PriorSd, 0, skew);
        }

        /// <summary>
        /// 用武将数据里记录的「初始均值」「初始标准差」创建信念。
        /// 每名武将、每项属性各有自己的初始观测，取代统一的 50 / 25。
        /// </summary>
        public static AbilityBelief CreateFromInitial(
            double initialMean,
            double initialSd,
            double skew = AbilityBelief.DefaultSkew,
            BeliefTuning tuning = null)
        {
            tuning ??= BeliefTuning.Default;
            double mean = initialMean < tuning.AbilityMin ? tuning.AbilityMin
                        : (initialMean > tuning.AbilityMax ? tuning.AbilityMax : initialMean);
            double sd = initialSd > 1e-6 ? initialSd : tuning.PriorSd;
            return new AbilityBelief(mean, sd * sd, 0, skew);
        }

        /// <summary>
        /// 本次观察实际使用的观测噪声：σ_obs = max(ratio·σ, min)；
        /// ratio ≤ 0 时退回固定 <see cref="BeliefTuning.ObservationSd"/>。
        /// </summary>
        public static double EffectiveObservationSd(AbilityBelief belief, BeliefTuning tuning = null)
        {
            tuning ??= BeliefTuning.Default;
            if (tuning.ObservationSdRatio <= 0) return tuning.ObservationSd;
            double scaled = tuning.ObservationSdRatio * belief.Sd;
            return scaled < tuning.MinObservationSd ? tuning.MinObservationSd : scaled;
        }

        /// <summary>用一次强度为 t 的任务观察真实值 v，返回更新后的信念。</summary>
        public static BeliefUpdateResult Observe(
            AbilityBelief belief,
            int trueValue,
            double intensity,
            BeliefTuning tuning = null)
        {
            tuning ??= BeliefTuning.Default;
            double t = intensity < 0 ? 0 : intensity;

            double obsSd = EffectiveObservationSd(belief, tuning);
            double priorPrecision = 1.0 / belief.Variance;
            double obsPrecision = 1.0 / (obsSd * obsSd);
            double gain = t * obsPrecision;

            double precision = priorPrecision + gain;
            double mean = (priorPrecision * belief.Mean + gain * trueValue) / precision;
            double variance = 1.0 / precision;

            double kalman = gain / precision;
            var after = new AbilityBelief(mean, variance, belief.Intensity + t, belief.Skew);
            return new BeliefUpdateResult(belief, after, kalman);
        }

        /// <summary>
        /// p(T) = 1 - base^(T + T0)，纯几何增长，无线性保底；
        /// 到达 MaxConfidence（默认 0.95）后不再增长。
        /// </summary>
        public static double Confidence(AbilityBelief belief, BeliefTuning tuning = null)
        {
            tuning ??= BeliefTuning.Default;
            double exp = belief.Intensity + tuning.InitialIntensityOffset;
            double p = 1.0 - Math.Pow(tuning.DoubtDecayBase, exp);
            if (p < 0) p = 0;
            if (p > tuning.MaxConfidence) p = tuning.MaxConfidence;
            return p;
        }

        /// <summary>
        /// 不对称可信区间。out 参数为取整并夹到 [AbilityMin, AbilityMax] 的上下界。
        /// </summary>
        public static void Interval(
            AbilityBelief belief,
            out int low,
            out int high,
            out double confidence,
            BeliefTuning tuning = null)
        {
            tuning ??= BeliefTuning.Default;
            double p = Confidence(belief, tuning);
            double sd = belief.Sd;

            double leftTail = (1.0 - p) * belief.Skew;            // 低于下界的概率
            double rightTail = (1.0 - p) * (1.0 - belief.Skew);   // 高于上界的概率

            double zLow = InvNormalCdf(leftTail);
            double zHigh = InvNormalCdf(1.0 - rightTail);

            double lo = belief.Mean + sd * zLow;
            double hi = belief.Mean + sd * zHigh;

            low = Round(lo);
            high = Round(hi);
            low = ClampInt(low, tuning.AbilityMin, tuning.AbilityMax);
            high = ClampInt(high, tuning.AbilityMin, tuning.AbilityMax);
            if (high < low) high = low;
            confidence = p;
        }

        /// <summary>形如 "52~68（60%）"。</summary>
        public static string Display(AbilityBelief belief, BeliefTuning tuning = null)
        {
            Interval(belief, out int low, out int high, out double p, tuning);
            return $"{low}~{high}（{p:P0}）";
        }

        /// <summary>标准正态分布的分位数（Acklam 近似，误差 &lt; 1.15e-9）。</summary>
        public static double InvNormalCdf(double p)
        {
            if (p <= 0.0) return double.NegativeInfinity;
            if (p >= 1.0) return double.PositiveInfinity;

            const double a1 = -3.969683028665376e+01, a2 = 2.209460984245205e+02,
                a3 = -2.759285104469687e+02, a4 = 1.383577518672690e+02,
                a5 = -3.066479806614716e+01, a6 = 2.506628277459239e+00;
            const double b1 = -5.447609879822406e+01, b2 = 1.615858368580409e+02,
                b3 = -1.556989798598866e+02, b4 = 6.680131188771972e+01,
                b5 = -1.328068155288572e+01;
            const double c1 = -7.784894002430293e-03, c2 = -3.223964580411365e-01,
                c3 = -2.400758277161838e+00, c4 = -2.549732539343734e+00,
                c5 = 4.374664141464968e+00, c6 = 2.938163982698783e+00;
            const double d1 = 7.784695709041462e-03, d2 = 3.224671290700398e-01,
                d3 = 2.445134137142996e+00, d4 = 3.754408661907416e+00;

            const double pLow = 0.02425, pHigh = 1.0 - pLow;

            if (p < pLow)
            {
                double q = Math.Sqrt(-2.0 * Math.Log(p));
                return (((((c1 * q + c2) * q + c3) * q + c4) * q + c5) * q + c6)
                       / ((((d1 * q + d2) * q + d3) * q + d4) * q + 1.0);
            }
            if (p > pHigh)
            {
                double q = Math.Sqrt(-2.0 * Math.Log(1.0 - p));
                return -(((((c1 * q + c2) * q + c3) * q + c4) * q + c5) * q + c6)
                       / ((((d1 * q + d2) * q + d3) * q + d4) * q + 1.0);
            }
            {
                double q = p - 0.5;
                double r = q * q;
                return (((((a1 * r + a2) * r + a3) * r + a4) * r + a5) * r + a6) * q
                       / (((((b1 * r + b2) * r + b3) * r + b4) * r + b5) * r + 1.0);
            }
        }

        /// <summary>标准正态分布的累积分布（用 erf 实现）。</summary>
        public static double NormalCdf(double x) => 0.5 * (1.0 + Erf(x / Math.Sqrt(2.0)));

        private static double Erf(double x)
        {
            // Abramowitz & Stegun 7.1.26 的变体：精度约 1.5e-7，足够显示用
            double sign = x < 0 ? -1.0 : 1.0;
            double ax = Math.Abs(x);
            double t = 1.0 / (1.0 + 0.3275911 * ax);
            double y = 1.0 - (((((1.061405429 * t - 1.453152027) * t) + 1.421413741) * t - 0.284496736) * t + 0.254829592) * t * Math.Exp(-ax * ax);
            return sign * y;
        }

        private static int Round(double v) => (int)Math.Round(v, MidpointRounding.AwayFromZero);

        private static int ClampInt(int v, int min, int max) => v < min ? min : (v > max ? max : v);
    }
}

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace FurkanGozukara.SwarmExtensions.MiniMaxH3References;

/// <summary>The sigma lists ComfyUI's schedulers give a MiniMax H3 video model, as the comma-separated knots of the Tela engine
/// (SECoursesTelaH3 'sigmas' input, Tela --knots). The knots are the video stream's shifted sigmas, ending in 0; Tela derives the
/// audio stream from them with its --shift video/audio pair, the way ComfyUI's MiniMaxH3SigmaShift does. Pure math with no SwarmUI
/// dependency, so tests/TelaSchedule checks it against ComfyUI's own numbers.</summary>
public static class TelaSchedule
{
    /// <summary>Pika H3 Flex's distilled 6-step list (ComfyUI-TeaCache 'pika_h3_flex' scheduler; also Tela's default knots).</summary>
    public static readonly double[] PikaH3Flex = [1.0, 0.972973, 0.923077, 0.8, 0.571429, 0.333333, 0.0];

    /// <summary>The schedulers this class reproduces exactly; any other one makes Tela use its own schedule.</summary>
    public static readonly string[] Supported = ["simple", "normal", "sgm_uniform", "beta", "pika_h3_flex"];

    /// <summary>ComfyUI's time_snr_shift in float32, as ModelSamplingDiscreteFlow computes its sigma table.</summary>
    public static float Shift(double shift, float t)
    {
        if (shift == 1.0)
        {
            return t;
        }
        return (float)shift * t / (1f + (float)(shift - 1.0) * t);
    }

    /// <summary>ModelSamplingDiscreteFlow.sigmas[index] (1000 timesteps, multiplier 1000).</summary>
    public static float TableSigma(double shift, int index)
    {
        float t = (float)(index + 1) / 1000f;
        t = t * 1000f / 1000f;
        return Shift(shift, t);
    }

    /// <summary>The sigmas (descending, ending in 0) ComfyUI's scheduler gives for these steps and video shift, or null when the
    /// scheduler is not reproduced here.</summary>
    public static double[] Sigmas(string scheduler, int steps, double shift)
    {
        if (steps < 1)
        {
            return null;
        }
        switch ((scheduler ?? "").Trim().ToLowerInvariant())
        {
            case "simple":
                {
                    List<double> sigmas = [];
                    double ss = 1000.0 / steps;
                    for (int x = 0; x < steps; x++)
                    {
                        sigmas.Add(TableSigma(shift, 999 - (int)(x * ss)));
                    }
                    sigmas.Add(0);
                    return [.. sigmas];
                }
            case "normal":
                return Normal(steps, shift, false);
            case "sgm_uniform":
                return Normal(steps, shift, true);
            case "beta":
                {
                    List<double> sigmas = [];
                    double last = -1;
                    for (int i = 0; i < steps; i++)
                    {
                        double p = 1.0 - (double)i / steps;
                        double t = Math.Round(BetaPpf(p, 0.6, 0.6) * 999.0, MidpointRounding.ToEven);
                        if (t != last)
                        {
                            sigmas.Add(TableSigma(shift, (int)t));
                        }
                        last = t;
                    }
                    sigmas.Add(0);
                    return [.. sigmas];
                }
            case "pika_h3_flex":
                return [.. PikaH3Flex];
            default:
                return null;
        }
    }

    /// <summary>ComfyUI's normal_scheduler (and sgm_uniform) on a flow model: linear in timestep from sigma_max to sigma_min.</summary>
    private static double[] Normal(int steps, double shift, bool sgm)
    {
        float start = TableSigma(shift, 999) * 1000f;
        float end = TableSigma(shift, 0) * 1000f;
        int count = sgm ? steps + 1 : steps;
        // torch.linspace in float32: the first half counts up from start, the second half down from end
        float step = count == 1 ? 0f : (end - start) / (count - 1);
        List<double> sigmas = [];
        for (int i = 0; i < count; i++)
        {
            if (sgm && i == count - 1)
            {
                break;
            }
            float ts = i < count / 2 ? start + step * i : end - step * (count - 1 - i);
            sigmas.Add(Shift(shift, ts / 1000f));
        }
        sigmas.Add(0);
        return [.. sigmas];
    }

    /// <summary>Knots text: six decimals, like the ComfyUI presets ("1.0,0.947368,0.857143,0.666667,0.0").</summary>
    public static string Knots(IEnumerable<double> sigmas)
    {
        return string.Join(",", sigmas.Select(s => Math.Round(s, 6).ToString("0.0#####", CultureInfo.InvariantCulture)));
    }

    /// <summary>scipy.stats.beta.ppf: the inverse regularized incomplete beta function, by bisection.</summary>
    public static double BetaPpf(double p, double a, double b)
    {
        if (p <= 0)
        {
            return 0;
        }
        if (p >= 1)
        {
            return 1;
        }
        double lo = 0, hi = 1;
        for (int i = 0; i < 200; i++)
        {
            double mid = (lo + hi) / 2;
            if (RegularizedIncompleteBeta(mid, a, b) < p)
            {
                lo = mid;
            }
            else
            {
                hi = mid;
            }
        }
        return (lo + hi) / 2;
    }

    public static double RegularizedIncompleteBeta(double x, double a, double b)
    {
        if (x <= 0)
        {
            return 0;
        }
        if (x >= 1)
        {
            return 1;
        }
        double front = Math.Exp(LogGamma(a + b) - LogGamma(a) - LogGamma(b) + a * Math.Log(x) + b * Math.Log(1 - x));
        if (x < (a + 1) / (a + b + 2))
        {
            return front * BetaContinuedFraction(x, a, b) / a;
        }
        return 1 - front * BetaContinuedFraction(1 - x, b, a) / b;
    }

    private static double BetaContinuedFraction(double x, double a, double b)
    {
        const double tiny = 1e-300;
        double qab = a + b, qap = a + 1, qam = a - 1;
        double c = 1, d = 1 - qab * x / qap;
        d = Math.Abs(d) < tiny ? tiny : d;
        d = 1 / d;
        double h = d;
        for (int m = 1; m <= 500; m++)
        {
            int m2 = 2 * m;
            double aa = m * (b - m) * x / ((qam + m2) * (a + m2));
            d = 1 + aa * d;
            d = Math.Abs(d) < tiny ? tiny : d;
            c = 1 + aa / c;
            c = Math.Abs(c) < tiny ? tiny : c;
            d = 1 / d;
            h *= d * c;
            aa = -(a + m) * (qab + m) * x / ((a + m2) * (qap + m2));
            d = 1 + aa * d;
            d = Math.Abs(d) < tiny ? tiny : d;
            c = 1 + aa / c;
            c = Math.Abs(c) < tiny ? tiny : c;
            d = 1 / d;
            double delta = d * c;
            h *= delta;
            if (Math.Abs(delta - 1) < 1e-15)
            {
                break;
            }
        }
        return h;
    }

    /// <summary>Lanczos approximation of ln(Gamma(x)) for x &gt; 0.</summary>
    public static double LogGamma(double x)
    {
        double[] coefficients = [0.99999999999980993, 676.5203681218851, -1259.1392167224028, 771.32342877765313,
            -176.61502916214059, 12.507343278686905, -0.13857109526572012, 9.9843695780195716e-6, 1.5056327351493116e-7];
        if (x < 0.5)
        {
            return Math.Log(Math.PI / Math.Abs(Math.Sin(Math.PI * x))) - LogGamma(1 - x);
        }
        x -= 1;
        double sum = coefficients[0];
        double t = x + 7.5;
        for (int i = 1; i < 9; i++)
        {
            sum += coefficients[i] / (x + i);
        }
        return 0.5 * Math.Log(2 * Math.PI) + (x + 0.5) * Math.Log(t) - t + Math.Log(sum);
    }
}

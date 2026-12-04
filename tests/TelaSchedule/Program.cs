using FurkanGozukara.SwarmExtensions.MiniMaxH3References;

// Expected lists: ComfyUI's comfy.samplers.calculate_sigmas on ModelSamplingDiscreteFlow at each shift, rounded to 6 decimals
// (G:/ComfyUI_V92/ComfyUI, December 4, 2026). The shift-6 simple 4-step list is the knots default of SECoursesTelaH3.
(double Shift, string Scheduler, int Steps, string Expected)[] cases =
[
    (12, "simple", 4, "1.0,0.972973,0.923077,0.8,0.0"),
    (12, "simple", 8, "1.0,0.988235,0.972973,0.952381,0.923077,0.878049,0.8,0.631579,0.0"),
    (12, "simple", 20, "1.0,0.995633,0.990826,0.985507,0.979592,0.972973,0.965517,0.957055,0.947368,0.93617,0.923077,0.907563,0.888889,0.865979,0.837209,0.8,0.75,0.679245,0.571429,0.387097,0.0"),
    (12, "simple", 3, "1.0,0.960058,0.85751,0.0"),
    (12, "normal", 8, "1.0,0.986488,0.968258,0.942318,0.902461,0.833383,0.68436,0.125984,0.0"),
    (12, "sgm_uniform", 8, "1.0,0.988393,0.973388,0.953237,0.924746,0.881385,0.807403,0.65266,0.0"),
    (12, "beta", 20, "1.0,0.998904,0.99654,0.993096,0.988448,0.982512,0.975175,0.966148,0.954852,0.940853,0.923361,0.900888,0.872421,0.835247,0.786611,0.720733,0.629442,0.503767,0.339077,0.145581,0.0"),
    (12, "beta", 8, "1.0,0.994988,0.982512,0.960745,0.923361,0.855292,0.720733,0.424908,0.0"),
    (6, "simple", 4, "1.0,0.947368,0.857143,0.666667,0.0"),
    (6, "simple", 8, "1.0,0.976744,0.947368,0.909091,0.857143,0.782609,0.666667,0.461538,0.0"),
    (6, "simple", 20, "1.0,0.991304,0.981818,0.971429,0.96,0.947368,0.933333,0.917647,0.9,0.88,0.857143,0.830769,0.8,0.763636,0.72,0.666667,0.6,0.514286,0.4,0.24,0.0"),
    (6, "simple", 3, "1.0,0.923183,0.750562,0.0"),
    (6, "normal", 8, "1.0,0.973156,0.937989,0.889917,0.820243,0.710183,0.510294,0.034783,0.0"),
    (6, "sgm_uniform", 8, "1.0,0.976899,0.947765,0.909878,0.858599,0.7853,0.671921,0.47322,0.0"),
    (6, "beta", 20, "1.0,0.99781,0.993103,0.986287,0.977159,0.965625,0.951553,0.934513,0.913604,0.888312,0.857632,0.819651,0.773712,0.717103,0.648276,0.563395,0.459259,0.336691,0.204149,0.078505,0.0"),
    (6, "beta", 8, "1.0,0.990026,0.965625,0.924455,0.857632,0.74717,0.563395,0.269767,0.0"),
    (12, "pika_h3_flex", 6, "1.0,0.972973,0.923077,0.8,0.571429,0.333333,0.0"),
];
int failures = 0;
foreach ((double shift, string scheduler, int steps, string expected) in cases)
{
    string actual = TelaSchedule.Knots(TelaSchedule.Sigmas(scheduler, steps, shift));
    if (actual != expected)
    {
        failures++;
        Console.WriteLine($"FAIL {scheduler} {steps} steps shift {shift}\n  expected {expected}\n  actual   {actual}");
    }
}
if (TelaSchedule.Sigmas("karras", 8, 12) is not null || TelaSchedule.Sigmas("simple", 0, 12) is not null)
{
    failures++;
    Console.WriteLine("FAIL unsupported schedulers must return null");
}
if (failures > 0)
{
    Console.WriteLine($"{failures} of {cases.Length + 1} checks failed");
    return 1;
}
Console.WriteLine($"PASS: {cases.Length + 1} schedule checks");
return 0;

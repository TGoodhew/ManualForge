using System.Diagnostics;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace EpCompare;

/// <summary>
/// The recogniser alone, on one input width and then on widths that change at every call: what #34
/// measured for CUDA with tools/probe-shape-changes.cs. The same widths then go round again, to show
/// whether a provider remembers a shape it has seen.
/// </summary>
internal static class ShapeProbe
{
    public static List<string> Run(string provider, int device, string models, int calls)
    {
        using var options = new SessionOptions { GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL };
        switch (provider)
        {
            case "cpu":
                break;
            case "directml":
                options.ExecutionMode = ExecutionMode.ORT_SEQUENTIAL;
                options.EnableMemoryPattern = false;
                options.AppendExecutionProvider_DML(device);
                break;
            case "cuda":
                options.AppendExecutionProvider_CUDA(device);
                break;
            default:
                throw new UsageException($"shapes does not measure {provider}.");
        }

        var clock = Stopwatch.StartNew();
        using var session = new InferenceSession(Path.Combine(models, "en_PP-OCRv5_mobile_rec_infer.onnx"), options);
        var lines = new List<string> { $"Session created in {clock.ElapsedMilliseconds:N0} ms" };
        var name = session.InputMetadata.Keys.First();
        var random = new Random(32);

        var fixedInput = Input(640);
        lines.Add($"First call: {Time(fixedInput):F1} ms");
        for (var i = 0; i < 20; i++)
            Time(fixedInput);
        Report("One width (8x3x48x640)", Enumerable.Range(0, calls).Select(_ => Time(fixedInput)).ToList());

        // Compare the mean with the mean of the widths themselves in mind: they average about 720.
        var varied = Enumerable.Range(0, calls).Select(_ => Input(48 * random.Next(2, 30))).ToList();
        Report("Width changing at every call", varied.Select(Time).ToList());
        Report("The same widths, second time round", varied.Select(Time).ToList());
        return lines;

        NamedOnnxValue Input(int width)
        {
            var data = new float[8 * 3 * 48 * width];
            for (var k = 0; k < data.Length; k += 97)
                data[k] = (float)random.NextDouble();
            return NamedOnnxValue.CreateFromTensor(name, new DenseTensor<float>(data, [8, 3, 48, width]));
        }

        double Time(NamedOnnxValue input)
        {
            var call = Stopwatch.StartNew();
            using var result = session.Run([input]);
            return call.Elapsed.TotalMilliseconds;
        }

        void Report(string label, List<double> times)
        {
            times.Sort();
            lines.Add($"{label}: mean {times.Average():F1} ms, median {times[times.Count / 2]:F1}, p95 {times[(int)(times.Count * 0.95)]:F1}");
        }
    }
}

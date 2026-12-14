using System.Text.RegularExpressions;

namespace PortableLocalChat;

internal sealed record SetupFile(string Label, string Path, long? ExpectedBytes = null)
{
    public bool Present
    {
        get
        {
            try
            {
                var size = new FileInfo(Path).Length;
                return ExpectedBytes is { } expected ? size == expected : size > 0;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                return false;
            }
        }
    }
}

internal sealed record CreativeModelFiles(
    string Id,
    string Name,
    SetupFile Executable,
    SetupFile Diffusion,
    SetupFile? Vae,
    SetupFile? Encoder,
    string? Problem)
{
    public IEnumerable<SetupFile> Required
    {
        get
        {
            yield return Executable;
            yield return Diffusion;
            if (Vae is not null)
                yield return Vae;
            if (Encoder is not null)
                yield return Encoder;
        }
    }


    public bool IsPresent => Problem is null && Required.All(file => file.Present);
}

internal static class SetupInventory
{
    public const string SdxlCheckpointName = "sd_xl_base_1.0.safetensors";
    public const long SdxlCheckpointBytes = 6_938_078_334;
    private const string IdeogramEncoderName = "Qwen3VL-8B-Instruct-Q4_K_M.gguf";
    private const string FluxEncoderName = "Qwen3-4B-Q4_K_M.gguf";
    private const string FluxModelName = "flux-2-klein-4b-Q8_0.gguf";
    private const string IdeogramModelName = "ideogram_4.6-Q4_K_M.gguf";
    private const string VaeName = "flux2_ae.safetensors";
    private const string IdeogramEncoderSnapshot = "Qwen--Qwen3-VL-8B-Instruct-GGUF-model-*";
    private static readonly Dictionary<string, string> CreativeModels = new(StringComparer.OrdinalIgnoreCase)
    {
        ["sdxl"] = "Stable Diffusion XL",
        ["flux"] = "FLUX.2 Klein 4B",
        ["ideogram"] = "Ideogram 4.6 Dev"
    };

    public static IReadOnlyCollection<string> CreativeModelIds => CreativeModels.Keys;

    public static IReadOnlyList<string> RuntimeFiles(string backend)
    {
        string[] common =
        [
            "llama-server.exe", "llama-server-impl.dll", "llama-common.dll", "llama.dll", "mtmd.dll",
            "ggml.dll", "ggml-base.dll", "ggml-cpu-x64.dll", "libomp.dll"
        ];
        return IsCuda(backend)
            ? [.. common, "ggml-cuda.dll", "cublas64_12.dll", "cublasLt64_12.dll", "cudart64_12.dll"]
            : common;
    }

    public static string RuntimeDirectory(string root, string backend) =>
        IsCuda(backend) ? Path.Combine(root, "runtime") : Path.Combine(root, "runtime", "cpu");

    public static bool IsCuda(string backend) =>
        backend.Equals("cuda", StringComparison.OrdinalIgnoreCase);

    public static string CreativeModelName(string model) =>
        CreativeModels.TryGetValue(model, out var name) ? name : throw new ArgumentException("Choose a creative model.", nameof(model));

    public static string DescribeFiles(string directory, IReadOnlyList<string> filenames)
    {
        var found = filenames.Count(name => new SetupFile(name, Path.Combine(directory, name)).Present);
        return found == filenames.Count ? "Present" : found == 0 ? "Missing" : "Incomplete";
    }

    public static CreativeModelFiles GetCreativeModel(string root, string backend, string model)
    {
        var name = CreativeModelName(model);
        var runtimeBackend = IsCuda(backend) ? "cuda" : "cpu";
        var creative = Path.Combine(root, "runtime", "creative");
        var models = Path.Combine(creative, "models");
        var sharedRuntime = new SetupFile("Image runtime", Path.Combine(creative, runtimeBackend, "sd-cli.exe"));
        var ideogramRuntime = new SetupFile("Image runtime", Path.Combine(creative, "ideogram", runtimeBackend, "sd-cli.exe"));
        if (model.Equals("sdxl", StringComparison.OrdinalIgnoreCase))
        {
            return new CreativeModelFiles(
                "sdxl", name,
                !sharedRuntime.Present && ideogramRuntime.Present ? ideogramRuntime : sharedRuntime,
                new SetupFile("SDXL 1.0 checkpoint", Path.Combine(models, SdxlCheckpointName), SdxlCheckpointBytes),
                null, null, null);
        }

        var vae = new SetupFile("FLUX.2 VAE", Path.Combine(models, VaeName));
        if (model.Equals("ideogram", StringComparison.OrdinalIgnoreCase))
        {
            return new CreativeModelFiles(
                "ideogram", name,
                ideogramRuntime,
                new SetupFile("Q4_K_M model", Path.Combine(models, IdeogramModelName)),
                vae,
                new SetupFile("Qwen3-VL 8B encoder", FindIdeogramEncoder(root, models)),
                null);
        }

        var encoder = Path.Combine(models, FluxEncoderName);
        var selection = Path.Combine(creative, "encoder.txt");
        string? problem = null;
        if (File.Exists(selection))
        {
            try
            {
                var relative = File.ReadAllText(selection).Trim();
                if (Regex.IsMatch(
                    relative, @"\Amodels\\(?:[A-Za-z0-9_-]+\\)?Qwen3-4B-Q4_K_M\.gguf\z",
                    RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking))
                {
                    encoder = Path.Combine(root, relative);
                }
                else
                {
                    problem = "The FLUX encoder reference in runtime/creative/encoder.txt is invalid.";
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                problem = "The FLUX encoder reference in runtime/creative/encoder.txt could not be read.";
            }
        }

        return new CreativeModelFiles(
            "flux", name,
            sharedRuntime,
            new SetupFile("Q8_0 model", Path.Combine(models, FluxModelName)),
            vae,
            new SetupFile("Qwen3 4B encoder", encoder),
            problem);
    }

    private static string FindIdeogramEncoder(string root, string creativeModels)
    {
        var preferred = Path.Combine(creativeModels, IdeogramEncoderName);
        if (File.Exists(preferred))
            return preferred;

        var chatModels = Path.Combine(root, "models");
        var standalone = Path.Combine(chatModels, IdeogramEncoderName);
        if (File.Exists(standalone))
            return standalone;
        if (!Directory.Exists(chatModels))
            return preferred;

        try
        {
            return Directory.EnumerateDirectories(chatModels, IdeogramEncoderSnapshot)
                .OrderBy(directory => directory, StringComparer.OrdinalIgnoreCase)
                .Select(directory => Path.Combine(directory, IdeogramEncoderName))
                .FirstOrDefault(File.Exists) ?? preferred;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return preferred;
        }
    }
}

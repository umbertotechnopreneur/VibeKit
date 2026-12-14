using System.Formats.Tar;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace PortableLocalChat;

internal sealed record KitComponent(
    string Id, string Name, string Destination, IReadOnlyList<string> Required,
    IReadOnlyList<DownloadAsset> Assets, string? ReuseWebRuntime = null);

internal static class KitComponentCatalog
{
    private const string LlamaRelease = "https://github.com/ggml-org/llama.cpp/releases/download/b11669/";
    private const string Detect = "https://huggingface.co/PaddlePaddle/PP-OCRv5_mobile_det_onnx/resolve/e6f4fa85f00e168c862bc462aebca69eef9b3d3d/";
    private const string Recognize = "https://huggingface.co/PaddlePaddle/latin_PP-OCRv5_mobile_rec_onnx/resolve/89d3a50e2c27e2e7cceeab0e944c25c807d5db4f/";
    private static readonly string[] WebRuntime = ["ort.js", "ort-wasm-simd-threaded.wasm"];
    private static readonly DownloadAsset WebArchive = new(
        "onnxruntime-web-1.24.3.tgz", "https://registry.npmjs.org/onnxruntime-web/-/onnxruntime-web-1.24.3.tgz",
        30848838, "d521349a11a1f6012ce6b21fcdafce310b3111bbb7552a1d1f7dcb2714b76d78");

    public static IReadOnlyList<KitComponent> List(string root, bool runtimes)
    {
        if (runtimes)
        {
            return
            [
                new("cpu", "llama.cpp CPU", SetupInventory.RuntimeDirectory(root, "cpu"),
                    SetupInventory.RuntimeFiles("cpu"),
                    [Llama("llama-b11669-bin-win-cpu-x64.zip", 19537886,
                        "37b3efcf962847ca869745fd4ccf7f5e7e8dacfeff9fa3523b4ca8cdc66d632b")]),
                new("cuda", "llama.cpp NVIDIA CUDA 12.4", SetupInventory.RuntimeDirectory(root, "cuda"),
                    SetupInventory.RuntimeFiles("cuda"),
                    [
                        Llama("llama-b11669-bin-win-cuda-12.4-x64.zip", 266582698,
                            "c2da1f73ed176ae093ac5aceb978a7b167a16113f6d74c6789eeaee2135cb8dc"),
                        Llama("cudart-llama-bin-win-cuda-12.4-x64.zip", 391443627,
                            "8c79a9b226de4b3cacfd1f83d24f962d0773be79f1e7b75c6af4ded7e32ae1d6")
                    ])
            ];
        }

        var web = Path.Combine(root, "artifacts", "web-ui");
        var ocr = Path.Combine(web, "ocr");
        var repair = Path.Combine(web, "repair");
        var ocrAssets = new List<DownloadAsset>
        {
            new("det.onnx", Detect + "inference.onnx", 4826518,
                "a431985659dc921974177a95adcfbb90fd9e51989a5e04d70d0b75f597b6e61d"),
            new("rec.onnx", Recognize + "inference.onnx", 8042023,
                "7888113072263cb471b93f66dd5e2ad70548dc526fa1ace760d0d973dd121498"),
            new("inference.yml", Recognize + "inference.yml", 6817,
                "0bbe984570f597af3638e50bdf2e8276f3ab26a61966096538b3b0d1849f5c84")
        };
        var repairAssets = new List<DownloadAsset>
        {
            new("lama.onnx",
                "https://huggingface.co/Carve/LaMa-ONNX/resolve/c3c0c9e468934d62e79c329e35d82dd09ff8c444/lama_fp32.onnx",
                208044816, "1faef5301d78db7dda502fe59966957ec4b79dd64e16f03ed96913c7a4eb68d6")
        };
        var ocrReuse = SetupInventory.DescribeFiles(repair, WebRuntime) == "Present" ? repair : null;
        var repairReuse = SetupInventory.DescribeFiles(ocr, WebRuntime) == "Present" ? ocr : null;
        if (ocrReuse is null)
            ocrAssets.Add(WebArchive);
        if (repairReuse is null)
            repairAssets.Add(WebArchive);
        return
        [
            new("ocr", "PP-OCRv5 Latin", ocr, [.. WebRuntime, "det.onnx", "rec.onnx", "dict.json"], ocrAssets, ocrReuse),
            new("repair", "LaMa background repair", repair, [.. WebRuntime, "lama.onnx"], repairAssets, repairReuse)
        ];
    }

    public static async Task InstallAsync(string root, KitComponent component, Action<string> progress,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var gate = SetupTransfer.Lock(root);
        SetupTransfer.AssertOrdinaryPath(component.Destination);
        var runtime = component.Id is "cpu" or "cuda";
        var current = SetupInventory.DescribeFiles(component.Destination, component.Required);
        if (current == "Present")
            return;
        if (current == "Incomplete" || (!runtime && Directory.Exists(component.Destination)))
            throw new IOException($"Move the incomplete package at {component.Destination} before reinstalling.");
        if (!runtime && !File.Exists(Path.Combine(root, "artifacts", "web-ui", "index.html")))
            throw new FileNotFoundException("The local web UI is missing. Use a kit with the web UI built from source.");
        if (runtime && !File.Exists(Path.Combine(component.Destination, "vcruntime140.dll")))
            throw new FileNotFoundException("The app-local Visual C++ runtime is missing. Export a complete kit first.");

        var scanner = SetupTransfer.FindDefender();
        var stage = SetupTransfer.CreateStage(root, SetupStageKind.Component);
        var payload = Path.Combine(stage, "payload");
        Directory.CreateDirectory(payload);
        try
        {
            var cached = await SetupTransfer.DownloadAndScanAsync(root, component.Assets, scanner, progress, cancellationToken);

            progress("Preparing the verified files");
            if (runtime)
            {
                foreach (var path in cached.Values)
                    await ExtractLlamaAsync(path, payload, component.Required, cancellationToken);
            }
            else
            {
                await PrepareDocumentToolsAsync(component, cached, payload, cancellationToken);
            }
            if (SetupInventory.DescribeFiles(payload, component.Required) != "Present")
                throw new InvalidDataException($"The extracted {component.Name} package is incomplete.");
            progress("Scanning extracted files");
            await SetupTransfer.ScanAsync(scanner, payload, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();

            SetupTransfer.AssertOrdinaryPath(component.Destination);
            Directory.CreateDirectory(Path.GetDirectoryName(component.Destination)!);
            if (runtime)
                PublishRuntime(payload, component.Destination);
            else
                Directory.Move(payload, component.Destination);
            foreach (var file in cached.Values)
                File.Delete(file);
        }
        finally
        {
            SetupTransfer.DeleteStage(root, stage, SetupStageKind.Component);
        }
    }

    private static DownloadAsset Llama(string name, long bytes, string hash) =>
        new(name, LlamaRelease + name, bytes, hash);

    private static async Task ExtractLlamaAsync(string filename, string payload, IReadOnlyList<string> required,
        CancellationToken cancellationToken)
    {
        using var archive = ZipFile.OpenRead(filename);
        foreach (var entry in archive.Entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (entry.FullName != entry.Name
                || (!required.Contains(entry.Name, StringComparer.OrdinalIgnoreCase)
                    && entry.Name != "LICENSE-LLVM-OpenMP"
                    && !Regex.IsMatch(entry.Name, @"\Aggml-(?:cpu-[a-z0-9-]+|rpc)\.dll\z", RegexOptions.CultureInvariant)))
                continue;
            var destination = Path.Combine(payload, entry.Name);
            await using var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                128 * 1024, FileOptions.Asynchronous);
            await using var input = entry.Open();
            await input.CopyToAsync(output, cancellationToken);
        }
    }

    private static void PublishRuntime(string source, string destination)
    {
        Directory.CreateDirectory(destination);
        // Publish the executable last, after its DLLs reach the kit.
        var files = Directory.EnumerateFiles(source)
            .OrderBy(path => Path.GetFileName(path).Equals("llama-server.exe", StringComparison.OrdinalIgnoreCase))
            .ToArray();
        foreach (var file in files)
        {
            var target = Path.Combine(destination, Path.GetFileName(file));
            if (File.Exists(target) || Directory.Exists(target))
                throw new IOException($"Setup will not replace {target}.");
        }
        var moved = new List<(string Source, string Target)>();
        try
        {
            foreach (var file in files)
            {
                var target = Path.Combine(destination, Path.GetFileName(file));
                File.Move(file, target);
                moved.Add((file, target));
            }
        }
        catch
        {
            foreach (var (file, target) in moved)
                File.Move(target, file);
            throw;
        }
    }

    private static async Task PrepareDocumentToolsAsync(KitComponent component, Dictionary<string, string> cached,
        string payload, CancellationToken cancellationToken)
    {
        if (component.ReuseWebRuntime is { } reuse)
        {
            SetupTransfer.AssertOrdinaryPath(reuse);
            foreach (var name in WebRuntime)
            {
                var origin = Path.Combine(reuse, name);
                SetupTransfer.AssertOrdinaryPath(origin);
                File.Copy(origin, Path.Combine(payload, name));
            }
        }
        else
        {
            await ExtractWebRuntimeAsync(cached[WebArchive.FileName], payload, cancellationToken);
        }
        var models = component.Id == "ocr" ? new[] { "det.onnx", "rec.onnx" } : new[] { "lama.onnx" };
        foreach (var name in models)
        {
            await using var input = File.OpenRead(cached[name]);
            await using var output = new FileStream(Path.Combine(payload, name), FileMode.CreateNew);
            await input.CopyToAsync(output, cancellationToken);
        }
        if (component.Id == "ocr")
        {
            var labels = await File.ReadAllTextAsync(cached["inference.yml"], new UTF8Encoding(false, true), cancellationToken);
            await File.WriteAllTextAsync(Path.Combine(payload, "dict.json"), CreateDictionary(labels), cancellationToken);
        }
    }

    private static async Task ExtractWebRuntimeAsync(string filename, string payload, CancellationToken cancellationToken)
    {
        await using var file = File.OpenRead(filename);
        await using var compressed = new GZipStream(file, CompressionMode.Decompress);
        using var archive = new TarReader(compressed);
        while (archive.GetNextEntry() is { } entry)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var name = entry.Name switch
            {
                "package/dist/ort.wasm.bundle.min.mjs" => "ort.js",
                "package/dist/ort-wasm-simd-threaded.wasm" => "ort-wasm-simd-threaded.wasm",
                _ => null
            };
            if (name is null || entry.EntryType is not (TarEntryType.RegularFile or TarEntryType.V7RegularFile)
                || entry.DataStream is not { } input)
                continue;
            await using var output = new FileStream(Path.Combine(payload, name), FileMode.CreateNew);
            await input.CopyToAsync(output, cancellationToken);
        }
    }

    private static string CreateDictionary(string yaml)
    {
        var match = Regex.Match(yaml,
            @"^PostProcess:\r?\n  name: CTCLabelDecode\r?\n  character_dict:\r?\n(?<entries>(?:  - [^\r\n]+\r?\n?)+)",
            RegexOptions.Multiline | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
        if (!match.Success)
            throw new InvalidDataException("The PP-OCRv5 model's character dictionary is missing.");
        var symbols = new List<string>();
        foreach (var line in match.Groups["entries"].Value.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var symbol = line[4..].TrimEnd('\r');
            if (symbol.Length >= 2 && symbol[0] == '\'' && symbol[^1] == '\'')
                symbol = symbol[1..^1].Replace("''", "'", StringComparison.Ordinal);
            if (symbol.Length != 1 && (symbol.Length != 2 || !char.IsSurrogatePair(symbol, 0)))
                throw new InvalidDataException("Unexpected entry in the PP-OCRv5 character dictionary.");
            symbols.Add(symbol);
        }
        if (symbols.Count != 836)
            throw new InvalidDataException("The PP-OCRv5 character dictionary is incomplete.");
        // The browser maps non-blank CTC class n to labels[n - 1].
        if (!symbols.Contains(" ", StringComparer.Ordinal))
            symbols.Add(" ");
        return JsonSerializer.Serialize(symbols);
    }
}

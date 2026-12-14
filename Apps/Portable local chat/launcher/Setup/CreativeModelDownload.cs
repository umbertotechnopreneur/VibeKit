using System.IO.Compression;
using System.Text.RegularExpressions;

namespace PortableLocalChat;

internal sealed record CreativeDownloadPlan(
    CreativeModelFiles Model, string Root, IReadOnlyList<DownloadAsset> Assets)
{
    public long Bytes => Assets.Sum(asset => asset.Bytes);
}

internal static class CreativeModelDownload
{
    private const string FluxTag = "master-1236-da52b0f";
    private const string IdeogramTag = "master-1239-786ac39";
    internal const string IdeogramTerms = "https://huggingface.co/ideogram-ai/Ideogram-4.6-dev";
    private const string FluxTerms = "https://huggingface.co/black-forest-labs/FLUX.2-klein-4B";
    private const string SdxlRepository = "stabilityai/stable-diffusion-xl-base-1.0";

    public static string TermsFor(CreativeModelFiles files) => files.Id switch
    {
        "sdxl" => "https://huggingface.co/" + SdxlRepository,
        "ideogram" => IdeogramTerms,
        _ => FluxTerms
    };

    public static CreativeDownloadPlan Plan(string root, string backend, CreativeModelFiles files)
    {
        var ideogram = files.Id == "ideogram";
        var cuda = SetupInventory.IsCuda(backend);
        var release = ideogram ? IdeogramTag : FluxTag;
        var assets = new List<DownloadAsset>();
        if (!files.Executable.Present)
        {
            assets.Add((ideogram, cuda) switch
            {
                (true, true) => Runtime(release, "sd-master-786ac39-bin-win-cuda12-x64.zip", 443918864,
                    "9aa6bce0e348b1cd4b93adbc90919fcb5f4939f7de23f405a608bdf54bf69c40"),
                (true, false) => Runtime(release, "sd-master-786ac39-bin-win-cpu-x64.zip", 20634230,
                    "10b9c14979d00c2061f2bf7f82c85087801241097e45dc3564aa016d0d71faa9"),
                (false, true) => Runtime(release, "sd-master-da52b0f-bin-win-cuda12-x64.zip", 443919262,
                    "03a971e4261d65a486e55472d1e9181571f2bb5c98214df60657e5d9776c349a"),
                _ => Runtime(release, "sd-master-da52b0f-bin-win-cpu-x64.zip", 20632868,
                    "0c45a0dfb7799e6987afb5ea81234f455be16b2dee5a0afcd1bf6415edced0f7")
            });
            if (cuda)
            {
                assets.Add(Runtime(release, "cudart-sd-bin-win-cu12-x64.zip", 563452046,
                    "fe20366827d357c00797eebb58244dddab7fd9a348d70090c3871004c320f38d"));
            }
        }

        if (!files.Diffusion.Present)
        {
            assets.Add(files.Id switch
            {
                "sdxl" => Weight(files.Diffusion, SdxlRepository,
                    "f298da3c058bd8f1f1c62f3ecfa775244a243897", SetupInventory.SdxlCheckpointName, SetupInventory.SdxlCheckpointBytes,
                    "31e35c80fc4829d14f90153f4c74cd59c90b779f6afe05a74cd6120b893f7e5b"),
                "ideogram" => Weight(files.Diffusion, "leejet/Ideogram-4.6-dev-GGUF",
                    "b04f25e3dbe125cfbcd83d4eeea372eef9ebd70b", "ideogram_4.6-Q4_K_M.gguf", 5808999520,
                    "9eab2ae11245f83db74bae76af1a6fae24d68f5de6fdcfb90ff8bd84a4323f0e"),
                _ => Weight(files.Diffusion, "leejet/FLUX.2-klein-4B-GGUF",
                    "3b1f5a9dc3abb32238b053aeb3d823c30afdacbd", "flux-2-klein-4b-Q8_0.gguf", 4300629440,
                    "0bba6951258ec8f92d51114a8fa13e66828297bfff58a738f52729b3ef66fa28")
            });
        }

        if (files.Vae is { Present: false } vae)
        {
            assets.Add(Weight(vae, "black-forest-labs/FLUX.2-klein-4B",
                "e7b7dc27f91deacad38e78976d1f2b499d76a294", "vae/diffusion_pytorch_model.safetensors", 168120878,
                "ca70d2202afe6415bdbcb8793ba8cd99fd159cfe6192381504d6c4d3036e0f04"));
        }

        if (files.Encoder is { Present: false } encoder)
        {
            assets.Add(ideogram
                ? Weight(encoder, "Qwen/Qwen3-VL-8B-Instruct-GGUF",
                    "f982a07559d4a2f6c8744d840bf6fccab30eea96", "Qwen3VL-8B-Instruct-Q4_K_M.gguf", 5027784800,
                    "67d1659bfe71b89d50b45a4ad1a9e5b997e5bb16ce5da66a6a6167abd569e9e2")
                : Weight(encoder, "Qwen/Qwen3-4B-GGUF",
                    "bc640142c66e1fdd12af0bd68f40445458f3869b", "Qwen3-4B-Q4_K_M.gguf", 2497280256,
                    "7485fe6f11af29433bc51cab58009521f205840f5b4ae3a32fa7f92e8534fdf5"));
        }

        return new CreativeDownloadPlan(files, root, assets);
    }

    public static async Task InstallAsync(
        CreativeDownloadPlan plan, Action<string> progress, CancellationToken cancellationToken)
    {
        if (plan.Model.Problem is not null)
            throw new InvalidOperationException(plan.Model.Problem);
        if (plan.Assets.Count == 0)
            return;
        cancellationToken.ThrowIfCancellationRequested();
        using var gate = SetupTransfer.Lock(plan.Root);

        var runtimeTarget = Path.GetDirectoryName(plan.Model.Executable.Path)!;
        var runtimeNeeded = plan.Assets.Any(asset => asset.Target is null);
        SetupTransfer.AssertOrdinaryPath(runtimeTarget);
        if (runtimeNeeded && (Directory.Exists(runtimeTarget) || File.Exists(runtimeTarget)))
            throw new IOException($"Incomplete image runtime. Move {runtimeTarget} before retrying.");

        foreach (var asset in plan.Assets.Where(asset => asset.Target is not null))
        {
            var target = asset.Target!;
            SetupTransfer.AssertOrdinaryPath(target);
            if (File.Exists(target) || Directory.Exists(target))
                throw new IOException($"The installer will preserve the existing file at {target}. Move it before retrying.");
        }

        var defender = SetupTransfer.FindDefender();
        var stage = SetupTransfer.CreateStage(plan.Root, SetupStageKind.Creative);
        var stagedRuntime = Path.Combine(stage, "runtime");
        var cleanupNote = string.Empty;
        try
        {
            var cachedFiles = await SetupTransfer.DownloadAndScanAsync(plan.Root, plan.Assets, defender, progress,
                cancellationToken);

            if (runtimeNeeded)
            {
                Directory.CreateDirectory(stagedRuntime);
                foreach (var asset in plan.Assets.Where(asset => asset.Target is null))
                    await ExtractRuntimeAsync(cachedFiles[asset.FileName], stagedRuntime, cancellationToken);
                if (!File.Exists(Path.Combine(stagedRuntime, "sd-cli.exe")))
                    throw new InvalidDataException("The image runtime archive does not contain sd-cli.exe.");
                progress("Scanning extracted runtime");
                await SetupTransfer.ScanAsync(defender, stagedRuntime, cancellationToken);
            }

            // Verified files are published without replacing existing files. Publish the
            // runtime last so an incomplete installation will not be offered for selection.
            cancellationToken.ThrowIfCancellationRequested();
            foreach (var asset in plan.Assets.Where(asset => asset.Target is not null))
            {
                var target = asset.Target!;
                SetupTransfer.AssertOrdinaryPath(target);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Move(cachedFiles[asset.FileName], target);
            }

            if (runtimeNeeded)
            {
                SetupTransfer.AssertOrdinaryPath(runtimeTarget);
                Directory.CreateDirectory(Path.GetDirectoryName(runtimeTarget)!);
                Directory.Move(stagedRuntime, runtimeTarget);
                foreach (var asset in plan.Assets.Where(asset => asset.Target is null))
                    File.Delete(cachedFiles[asset.FileName]);
            }
        }
        finally
        {
            try
            {
                // The unique directory was created above. Its contents are regular files
                // with fixed names and are never taken from archive paths or link metadata.
                SetupTransfer.DeleteStage(plan.Root, stage, SetupStageKind.Creative);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                cleanupNote = $"Temporary download files remain at {stage}";
                progress(cleanupNote);
            }
        }

        if (cleanupNote.Length != 0)
            throw new IOException(cleanupNote);
    }

    private static DownloadAsset Runtime(string tag, string filename, long bytes, string hash) =>
        new(filename, $"https://github.com/leejet/stable-diffusion.cpp/releases/download/{tag}/{filename}", bytes, hash);

    private static DownloadAsset Weight(SetupFile target, string repository, string revision, string filename,
        long bytes, string hash) =>
        new(Path.GetFileName(target.Path), $"https://huggingface.co/{repository}/resolve/{revision}/{filename}",
            bytes, hash, target.Path);

    private static async Task ExtractRuntimeAsync(string filename, string destination, CancellationToken cancellationToken)
    {
        using var archive = ZipFile.OpenRead(filename);
        foreach (var entry in archive.Entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!Regex.IsMatch(entry.FullName, @"\A(?:sd-cli\.exe|[\w.-]+\.(?:dll|txt)|LICENSE)\z",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking))
                continue;

            var local = Path.Combine(destination, entry.FullName);
            await using var source = entry.Open();
            await using var target = new FileStream(local, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                128 * 1024, FileOptions.Asynchronous);
            await source.CopyToAsync(target, cancellationToken);
        }
    }

}

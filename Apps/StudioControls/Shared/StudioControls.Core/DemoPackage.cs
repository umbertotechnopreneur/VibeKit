using System.Text.Json;
using System.Text.Json.Serialization;

namespace VibeKit.StudioControls.Core;

public sealed record DemoProject(string Id, string Name, string Title, string Eyebrow, string Subtitle,
    string Description, string[] Links, bool VibeWare, bool SoundEnabled, double SoundVolume)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool IntroLanguageNotice { get; init; }
}

public sealed record DemoLogo(string Extension, byte[] Data)
{
    public const int MaxLogoBytes = 16 * 1024 * 1024;

    public static DemoLogo FromBytes(byte[] data)
    {
        ArgumentNullException.ThrowIfNull(data);
        if (data.Length > MaxLogoBytes) throw new InvalidDataException("The demo logo exceeds 16 MB.");
        ReadOnlySpan<byte> bytes = data;
        if (bytes.StartsWith((ReadOnlySpan<byte>)[137, 80, 78, 71, 13, 10, 26, 10])) return new(".png", data);
        if (bytes.StartsWith((ReadOnlySpan<byte>)[255, 216, 255])) return new(".jpg", data);
        if (bytes.StartsWith("BM"u8)) return new(".bmp", data);
        throw new InvalidDataException("Use a PNG, JPEG or BMP demo logo.");
    }

    internal void Validate()
    {
        if (FromBytes(Data).Extension != Extension) throw new InvalidDataException("Invalid demo logo extension.");
    }
}

public sealed record DemoPackage(string Format, int Version, DemoProject Project, Workflow Workflow,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DemoLogo? Logo = null)
{
    public const string FormatName = "studio-controls-demo";
    public const int MaxPackageBytes = 24 * 1024 * 1024;

    private static readonly JsonSerializerOptions PackageJson = new(SettingsStore.JsonOptions)
    {
        PropertyNameCaseInsensitive = false,
        NumberHandling = JsonNumberHandling.Strict,
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true,
        AllowDuplicateProperties = false
    };

    public static DemoPackage Create(WorkflowProject project, Workflow workflow, ProjectSettings settings, DemoLogo? logo = null)
    {
        settings.Validate();
        if (!string.IsNullOrWhiteSpace(settings.Logo) && logo is null)
            throw new InvalidDataException("The selected project logo must be included in the demo.");
        var profile = new DemoProject(project.Id, project.Name, settings.Name, settings.Eyebrow, settings.Subtitle,
            settings.Description, [.. settings.Links], settings.VibeWare, settings.SoundEnabled, settings.SoundVolume)
        { IntroLanguageNotice = settings.IntroLanguageNotice };
        var result = new DemoPackage(FormatName, 1, profile, WithLegacyCards(workflow, settings), logo);
        result.Validate();
        return result;
    }

    public ProjectSettings ToProjectSettings(string logoPath = "") => new()
    {
        Name = Project.Title, Eyebrow = Project.Eyebrow, Subtitle = Project.Subtitle, Description = Project.Description,
        Links = [.. Project.Links], VibeWare = Project.VibeWare, SoundEnabled = Project.SoundEnabled,
        SoundVolume = Project.SoundVolume, Logo = logoPath, IntroLanguageNotice = Project.IntroLanguageNotice
    };

    private static Workflow WithLegacyCards(Workflow workflow, ProjectSettings settings)
    {
        var fallback = WorkflowStepCards.FromProject(settings);
        return workflow with { Steps = workflow.Steps.Select(step => step.Cards is null ? step with { Cards = fallback } : step).ToArray() };
    }

    public void Validate()
    {
        if (Format != FormatName || Version != 1) throw new InvalidDataException("Unsupported Studio Controls demo format or version.");
        ArgumentNullException.ThrowIfNull(Project);
        ArgumentNullException.ThrowIfNull(Project.Links);
        ArgumentNullException.ThrowIfNull(Workflow);
        WorkflowLibrary.CheckId(Project.Id);
        WorkflowLibrary.CheckName(Project.Name);
        ToProjectSettings().Validate();
        Workflow.Validate();
        if (Workflow.Steps.Any(step => step.Cards is null))
            throw new InvalidDataException("Each demo step must include its chapter and comparison settings.");
        Logo?.Validate();
    }

    public byte[] Serialize()
    {
        Validate();
        byte[] data = JsonSerializer.SerializeToUtf8Bytes(this, PackageJson);
        if (data.Length > MaxPackageBytes) throw new InvalidDataException("Demo package is too large.");
        return data;
    }

    public static DemoPackage Parse(ReadOnlySpan<byte> data)
    {
        if (data.Length > MaxPackageBytes) throw new InvalidDataException("Demo package is too large.");
        if (data.StartsWith((ReadOnlySpan<byte>)[0xef, 0xbb, 0xbf])) data = data[3..];
        try
        {
            var package = JsonSerializer.Deserialize<DemoPackage>(data, PackageJson) ?? throw new InvalidDataException("Empty demo.");
            package.Validate();
            return package;
        }
        catch (Exception error) when (error is JsonException or ArgumentException)
        {
            throw new InvalidDataException("Invalid Studio Controls demo. " + error.Message, error);
        }
    }

    public WorkflowLibrary MergeInto(WorkflowLibrary library, ProjectSettings? existingProjectSettings = null)
    {
        Validate();
        var projects = library.Projects.ToList();
        int index = projects.FindIndex(p => p.Id == Project.Id);
        var workflows = index < 0 ? new List<Workflow>() : projects[index].Workflows.ToList();
        int selected = workflows.FindIndex(w => w.Id == Workflow.Id);
        for (int i = 0; i < workflows.Count; i++)
            if (i != selected && existingProjectSettings is not null)
                workflows[i] = WithLegacyCards(workflows[i], existingProjectSettings);
        if (selected < 0) workflows.Add(Workflow);
        else workflows[selected] = Workflow;
        var replacement = new WorkflowProject(Project.Id, Project.Name, [.. workflows], Workflow.Id);
        if (index < 0) projects.Add(replacement);
        else projects[index] = replacement;
        // 'with' carries the disk revision used by the workflow library's optimistic writer.
        var merged = library with { ActiveProjectId = Project.Id, Projects = [.. projects] };
        merged.Validate();
        return merged;
    }
}

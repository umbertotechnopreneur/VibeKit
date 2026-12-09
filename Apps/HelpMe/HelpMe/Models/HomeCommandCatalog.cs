// SPDX-License-Identifier: MIT
/* VBWR B
 *
 * Project: HelpMe
 * Repository: https://github.com/umbertotechnopreneur/PromptMeUp
 * Creator: Umberto Giacobbi | https://umbertogiacobbi.biz
 *
 * VibeWare: Human intent, AI execution, and plenty of tokens
 * Manifesto: https://umbertogiacobbi.biz/vibeware/manifesto
 *
 * Copyright (c) 2026 Umberto Giacobbi
 * License: MIT - see LICENSE
 *
 * VBWR E */


using System.Globalization;

namespace HelpMe.Models;

/// <summary>Names one field of a CLI task and the option that receives its value.</summary>
internal sealed record HomeCommandField(string LabelKey, string? Option = null, bool Optional = false);

/// <summary>Describes one task using the same arguments and translations as its command-line entry point.</summary>
internal sealed record HomeCommand(string LabelKey, string HelpKey, string[] Arguments, HomeCommandField[]? Fields = null)
{
    /// <summary>Builds individual parser arguments, keeping positional text separate from CLI switches.</summary>
    internal string[] Bind(IReadOnlyList<string> values)
    {
        var fields = Fields ?? [];
        if (values.Count != fields.Length) throw new ArgumentException("Incorrect field count.", nameof(values));
        var arguments = new List<string>(Arguments);
        string? positional = null;
        for (var index = 0; index < fields.Length; index++)
        {
            var value = values[index].Trim();
            var field = fields[index];
            if (value.Length == 0 && field.Optional) continue;
            ArgumentException.ThrowIfNullOrWhiteSpace(value);
            if (field.Option == "--") positional = value;
            else
            {
                if (field.Option is not null) arguments.Add(field.Option);
                arguments.Add(value);
            }
        }
        if (positional is not null) arguments.AddRange(["--", positional]);
        return arguments.ToArray();
    }
}

/// <summary>Lists the launchable CLI tasks, including variants with different required inputs.</summary>
internal static class HomeCommandCatalog
{
    internal static IReadOnlyList<HomeCommand> All { get; } =
    [
        new("Home.Chat", "Help.Chat", ["--chat"]),
        new("Catalog.Ask", "Help.Query", ["--query"], [new("Catalog.Text")]),
        new("Catalog.Direct", "Direct.Help", ["--direct"], [new("Catalog.Text", "--")]),
        new("Home.Diagnose", "Diagnose.Help", ["--diagnose"], [new("Home.ErrorRequest", "--")]),
        new("Catalog.DiagnoseFile", "Diagnose.Help", ["--diagnose"], [new("Catalog.Source", "--file")]),
        new("Home.Script", "Script.Help", ["--script"], [new("Catalog.Text", "--"), new("Catalog.Source", "--file", true), new("Catalog.Target", "--output", true)]),
        new("Catalog.Plan", "Plan.Help", ["--plan"], [new("Help.Argument.Goal", "--")]),
        new("Catalog.Resume", "Plan.Help", ["--plan"], [new("Catalog.PlanId", "--resume")]),
        new("Catalog.Copy", "Help.Browse.PreviewDestination", ["--preview", "copy"], [new("Catalog.Source", "--file"), new("Catalog.Target", "--output"), new("Catalog.Pattern", "--pattern", true)]),
        new("Catalog.Move", "Help.Browse.PreviewDestination", ["--preview", "move"], [new("Catalog.Source", "--file"), new("Catalog.Target", "--output"), new("Catalog.Pattern", "--pattern", true)]),
        new("Catalog.Rename", "Preview.Help", ["--preview", "rename"], [new("Catalog.Source", "--file"), new("Catalog.Prefix", "--prefix"), new("Catalog.Pattern", "--pattern", true)]),
        new("Catalog.Delete", "Help.Browse.PreviewDelete", ["--preview", "delete"], [new("Catalog.Source", "--file"), new("Catalog.Pattern", "--pattern", true)]),
        new("Home.Memories", "Help.Memories", ["--memories"]),
        new("Catalog.Remember", "MemoryCli.RememberHelp", ["--remember"], [new("Catalog.Memory")]),
        new("Catalog.Forget", "MemoryCli.ForgetHelp", ["--forget"], [new("Catalog.MemoryId")]),
        new("Home.Skills", "Help.Skills", ["--skills"]),
        new("Catalog.Learning", "Help.Learning", ["--learning"]),
        new("Catalog.Proposals", "Help.Proposals", ["--proposals"]),
        new("Catalog.Dream", "Help.Dream", ["--dream"]),
        new("Catalog.Heartbeat", "Help.Heartbeat", ["--heartbeat"]),
        new("Home.Settings", "Help.Setup", ["--setup"]),
        new("Catalog.AI", "AiSettings.Help", ["--ai-setup"]),
        new("Catalog.Theme", "Theme.Help", ["--theme"]),
        new("Catalog.Status", "Help.Status", ["--status"]),
        new("Catalog.Costs", "Help.Costs", ["--costs"]),
        new("Catalog.Test", "Help.Test", ["--test-ai"]),
        new("Catalog.Logs", "Help.PrepareLogs", ["--prepare-logs"]),
        new("Catalog.Where", "Help.Where", ["--where"]),
        new("Catalog.Path", "Help.Path", ["--path"]),
        new("Path.Preview.Status", "Help.Path", ["--path", "status"]),
        new("Path.Install", "Help.Path", ["--path", "install"]),
        new("Path.Remove", "Help.Path", ["--path", "remove"]),
        new("Catalog.Font", "Help.Font", ["--install-font"]),
        new("Catalog.FontPreview", "Help.DryRun", ["--install-font", "--dry-run"]),
        new("Catalog.Version", "Help.Version", ["--version"]),
        new("Catalog.Licenses", "Help.ThirdParty", ["--third-party"]),
        new("About.Title", "Help.About", ["--about"]),
        new("Home.Help", "Help.Browse.CommandList", ["--help"]),
        new("Catalog.Reset", "Help.Browse.Reset", ["--reset"]),
        new("Catalog.ResetAll", "Help.Browse.Reset", ["--reset", "all"]),
        new("Catalog.Lenna", "Help.Lenna", ["--lenna"]),
    ];

    /// <summary>Finds tasks by localized activity, CLI name, or description and ranks the closest matches first.</summary>
    internal static IReadOnlyList<HomeCommand> Find(string query, Func<string, string> translate, CultureInfo culture)
    {
        var words = query.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (words.Length == 0) return All;
        var terms = words.Length > 1 ? words.Where(word => word.Length > 2).ToArray() : words;
        if (terms.Length == 0) terms = words;
        var compare = culture.CompareInfo;
        const CompareOptions options = CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace;
        return All.Select(command =>
        {
            var label = translate(command.LabelKey);
            var syntax = string.Join(' ', command.Arguments);
            var description = translate(command.HelpKey);
            var score = terms.Sum(term => compare.IndexOf(label, term, options) >= 0 ? 3
                : compare.IndexOf(syntax, term, options) >= 0 ? 2 : compare.IndexOf(description, term, options) >= 0 ? 1 : 0);
            return (command, score);
        }).Where(match => match.score > 0).OrderByDescending(match => match.score).Select(match => match.command).ToArray();
    }
}

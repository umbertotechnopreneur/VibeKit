// SPDX-License-Identifier: MIT
namespace HelpMe.Services;

/// <summary>Creates and validates an assistant name for local display.</summary>
internal static class AssistantNamePolicy
{
    private static readonly string[] GivenNames =
        ["Jack", "Alex", "Emma", "Maya", "Leo", "Nora", "Sam", "Iris", "Jamie", "Robin"];

    private static readonly string[] Surnames =
        ["Smith", "Reed", "Rivera", "Chen", "Martin", "Brooks", "Park", "Silva", "Morgan", "Taylor"];

    /// <summary>Combines independently selected given names and surnames.</summary>
    internal static string Generate() =>
        $"{GivenNames[Random.Shared.Next(GivenNames.Length)]} {Surnames[Random.Shared.Next(Surnames.Length)]}";

    /// <summary>Requires a nonblank name and applies the same local safety limits as a nickname.</summary>
    internal static string Normalize(string? value, ISensitiveDataRedactor redactor)
    {
        var name = PreferredNamePolicy.Normalize(value, redactor);
        return name.Length > 0 ? name : throw new ArgumentException("The assistant name is required.", nameof(value));
    }
}

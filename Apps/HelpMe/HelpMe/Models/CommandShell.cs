// SPDX-License-Identifier: MIT
namespace HelpMe.Models;

/// <summary>Identifies the interpreter used for reviewed commands, independently of script language.</summary>
public enum CommandShell
{
    Auto,
    PowerShell,
    Bash,
    Cmd
}

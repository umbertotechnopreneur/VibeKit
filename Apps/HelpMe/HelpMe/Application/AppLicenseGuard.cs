// SPDX-License-Identifier: MIT
using HelpMe.Models;
using HelpMe.Services;

namespace HelpMe.Application;

/// <summary>Blocks operational commands before storage, provider calls, or process execution after expiration.</summary>
public sealed class AppLicenseGuard(IAppLicenseService licenses)
{

    #region Properties

    public bool AllowsCommands => licenses.Current.AllowsCommands;
    public AppLicense Current => licenses.Current;

    #endregion

    #region Methods

    /// <summary>Refreshes entitlement while preserving only Help and About when the license is inactive.</summary>
    public async Task<bool> CheckAsync(AppCommand command, CancellationToken cancellationToken)
    {
        await licenses.RefreshAsync(cancellationToken).ConfigureAwait(false);

        return command is AppCommand.Help or AppCommand.About || AllowsCommands;
    }

    /// <summary>Rechecks entitlement before an already-open session starts paid work.</summary>
    public async Task RequireAsync(CancellationToken cancellationToken)
    {
        if (!await CheckAsync(AppCommand.Chat, cancellationToken).ConfigureAwait(false))
            throw new AppLicenseDeniedException(Current);
    }

    #endregion

}

/// <summary>Reports that an active workflow no longer has entitlement to continue.</summary>
public sealed class AppLicenseDeniedException : InvalidOperationException
{
    /// <summary>Carries the current license state for the caller to present.</summary>
    public AppLicenseDeniedException(AppLicense license) : base("The current license does not allow this operation.")
    {
        License = license;
    }

    public AppLicense License { get; }
}

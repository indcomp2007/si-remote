namespace SIRemote;

/// <summary>
/// 2.8: the admin program is built twice from the same code (build.cmd): <b>AdminSetup.exe</b> = SI Remote Admin, for Solution Infotech, and
/// <b>LocalAdminSetup.exe</b> = SI Remote Local Admin, for a client's own admins (compile constant APP_LOCALADMIN, as well as APP_ADMIN).
/// They differ only in name, colour of the page, where they keep their files and which update they take, so both can be on one PC.
/// </summary>
internal static class AppFlavor
{
#if APP_LOCALADMIN
    public const bool Local = true;
    public const string Name = "SI Remote Local Admin";
    /// <summary>What the program says it is when it pairs; the service gives it the "localadmin" update.</summary>
    public const string Platform = "windows-local";
    public const string ReleaseKind = "localadmin";
    public const string SetupName = "LocalAdminSetup";
    /// <summary>The start of its own files in %LocalAppData%\SIRemote (localadmin.dat, localadmin.log, …).</summary>
    public const string DataTag = "localadmin";
    public const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\SIRemoteLocalAdmin";
    public const string Purpose = "Look after your organisation's PCs, laptops and servers";
#else
    public const bool Local = false;
    public const string Name = "SI Remote Admin";
    public const string Platform = "windows";
    public const string ReleaseKind = "admin";
    public const string SetupName = "AdminSetup";
    public const string DataTag = "admin";
    public const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\SIRemoteAdmin";
    public const string Purpose = "Manage your SI Remote servers and PCs";
#endif
    public const string ExeName = Name + ".exe";
    /// <summary>The page's own data folder (WebView2); each program keeps its own sign-in cookies and storage.</summary>
    public const string WebViewFolder = Local ? "webview-localadmin" : "webview";
    public const string UpdateFolder = Local ? "update-localadmin" : "update";
}

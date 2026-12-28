namespace OpenPCManager.App;

/// <summary>Our own icons, drawn for this app in the colours of its sky. Decorative: the text beside them carries the meaning.</summary>
public static class Art
{
    private const string Folder = "pack://application:,,,/openPCManager;component/Assets/Icons/";

    public static string Check => Folder + "check.png";
    public static string Security => Folder + "security.png";
    public static string Clean => Folder + "clean.png";
    public static string Boost => Folder + "boost.png";
    public static string Startup => Folder + "startup.png";
    public static string Uninstall => Folder + "uninstall.png";
    public static string Leftovers => Folder + "leftovers.png";
    public static string History => Folder + "history.png";
    public static string Settings => Folder + "settings.png";
    public static string Files => Folder + "files.png";
    public static string Web => Folder + "web.png";
    public static string Hardware => Folder + "hardware.png";
}

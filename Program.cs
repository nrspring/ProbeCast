using Avalonia;
using ProbeCast.Web;

namespace ProbeCast;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        if (args is ["--allow-wifi-port", var text] && int.TryParse(text, out int port))
            return WindowsFirewall.AllowPort(port);

        return AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .StartWithClassicDesktopLifetime(args);
    }
}

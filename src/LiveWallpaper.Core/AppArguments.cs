using System.Globalization;

namespace LiveWallpaper.Core;

/// <summary>
/// Command-line arguments of LiveWallpaper.exe: <c>--page settings</c> opens Settings (the tray uses it), and
/// <c>--finish-update &lt;pid&gt;</c> is passed by the previous build after an in-place update, so this one waits for it to exit.
/// Anything else is ignored.
/// </summary>
public sealed record AppArguments(bool OpenSettings, int? FinishUpdatePid)
{
    public static AppArguments Parse(IReadOnlyList<string> args)
    {
        var openSettings = false;
        int? finishUpdatePid = null;
        for (var i = 0; i < args.Count; i++)
        {
            switch (args[i])
            {
                case "--page" when i + 1 < args.Count:
                    openSettings = args[++i] == "settings";
                    break;
                case "--finish-update" when i + 1 < args.Count:
                    finishUpdatePid = int.TryParse(args[++i], NumberStyles.None, CultureInfo.InvariantCulture, out var pid) && pid > 0 ? pid : null;
                    break;
            }
        }
        return new AppArguments(openSettings, finishUpdatePid);
    }
}

using System.IO;
using System.Runtime.CompilerServices;

namespace Toolbox.Tests;

internal static class TestSetup
{
    /// <summary>
    /// The app's code writes to its log as it works. A test run has a log of
    /// its own, so that nothing a test does shows up in the log of the copy
    /// of Toolbox that is installed on the PC the tests run on. It is set
    /// before any test touches the app's paths, which read the environment
    /// once.
    /// </summary>
    [ModuleInitializer]
    internal static void KeepOutOfTheInstalledCopysLog()
    {
        var folder = Path.Combine(Path.GetTempPath(), "Toolbox.Tests");
        Directory.CreateDirectory(folder);
        Environment.SetEnvironmentVariable("TOOLBOX_LOG_PATH", Path.Combine(folder, "toolbox.log"));
    }
}

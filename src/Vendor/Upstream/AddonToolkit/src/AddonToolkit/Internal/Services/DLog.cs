namespace AddonToolkit.Internal.Services;

internal static class DLog
{
    internal static void Verbose(string message) =>
        DalamudServices.Current?.Log.Verbose(message);

    internal static void Debug(string message) =>
        DalamudServices.Current?.Log.Debug(message);

    internal static void Information(string message) =>
        DalamudServices.Current?.Log.Information(message);

    internal static void Warning(string message) =>
        DalamudServices.Current?.Log.Warning(message);

    internal static void Error(Exception exception) =>
        DalamudServices.Current?.Log.Error(exception, exception.Message);

    internal static void Error(string message, Exception? exception = null)
    {
        if (exception is null)
            DalamudServices.Current?.Log.Error(message);
        else
            DalamudServices.Current?.Log.Error(exception, message);
    }
}

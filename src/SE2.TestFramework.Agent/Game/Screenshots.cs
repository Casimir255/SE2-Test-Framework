using Keen.VRage.Core;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.Library.Filesystem;
using Keen.VRage.Library.Threading;
using Keen.VRage.Library.Utils;
using Keen.VRage.Render.Contracts;
using SE2.TestFramework.Protocol;
using SE2Core;
using KeenTask = Keen.VRage.Library.Threading.Task;

namespace SE2.TestFramework.Agent.Game;

/// <summary>
/// Saves the game view to a file. Verified against 4.1.1.97 by decompile:
///   clientSession.Get&lt;RenderContracts&gt;().GetMainTarget().TakeScreenshotAsync(file, downsample, crop, withoutUi,
///   awaitWrite) is public (BlueprintExtensions.TakeScreenshotAsync uses it for thumbnails). It captures the next
///   frame and completes when the file is written and closed. The file's extension picks the format.
///   A FileHandleWritable is relative to one of the game's own folders, never a free path, so the picture
///   goes to the game's temp folder first and is then moved.
/// </summary>
internal static class Screenshots
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(20);

    public static async System.Threading.Tasks.Task<ScreenshotResult> TakeAsync(ScreenshotParams p)
    {
        string path = Path.GetFullPath(p.Path ?? ScreenshotParams.NewDefaultPath(DateTime.Now));
        if (Path.Exists(path))
            throw Taken(path);
        CreateFolder(path);

        var written = new System.Threading.Tasks.TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        string extension = Path.GetExtension(path).ToLowerInvariant();
        await Dispatch.OnClientTick(() =>
        {
            Session client = Sessions.Client ?? throw new RpcException(ErrorCodes.NoWorldLoaded, "No client session.");
            FileHandleWritable temp = FileSystem.Temp.GetFileHandleWritable($"se2test-{Guid.NewGuid():N}{extension}");
            CaptureKeen(client.Get<RenderContracts>().GetMainTarget(), temp, p.HideUi, written).SkipWait();
            return true;
        });

        string file;
        try
        {
            file = await Blueprints.WithTimeout(written.Task, "taking the screenshot (is the game window minimized?)", Timeout);
        }
        catch (RpcException)
        {
            // A picture that arrives after this is deleted by CaptureKeen; one that just did, here.
            if (!written.TrySetCanceled() && written.Task.IsCompletedSuccessfully)
                Delete(written.Task.Result);
            throw;
        }

        try
        {
            File.Move(file, path, overwrite: false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Delete(file);
            throw Path.Exists(path) ? Taken(path) : new RpcException(ErrorCodes.InvalidParams, $"Can't write {path}: {ex.Message}");
        }
        return new ScreenshotResult { Path = path, Size = new FileInfo(path).Length };
    }

    private static async KeenTask CaptureKeen(MainRenderTarget target, FileHandleWritable temp, bool hideUi, System.Threading.Tasks.TaskCompletionSource<string> written)
    {
        string file = "";
        try
        {
            // Not the session's lifetime: that would leave the file behind when the world unloads meanwhile.
            await KeenTask.SetLifetime(Singleton<FileSystem>.Instance.Lifetime);
            await target.TakeScreenshotAsync(temp, null, null, withoutUi: hideUi, awaitWrite: true);
            file = temp.GetAbsolutePath(); // throws while the file does not exist
            if (!written.TrySetResult(file))
                Delete(file);
        }
        catch (Exception ex)
        {
            if (file.Length == 0 && temp.Exists())
                file = temp.GetAbsolutePath(); // half written
            Delete(file);
            written.TrySetException(new RpcException(ErrorCodes.InternalError, $"The screenshot failed: {ex.Message}"));
        }
    }

    private static void CreateFolder(string path)
    {
        try { Directory.CreateDirectory(Path.GetDirectoryName(path)!); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            throw new RpcException(ErrorCodes.InvalidParams, $"Can't create the folder of {path}: {ex.Message}");
        }
    }

    private static RpcException Taken(string path) => new(ErrorCodes.InvalidParams, $"{path} already exists. Give a new file name.");

    private static void Delete(string file)
    {
        try
        {
            if (file.Length > 0)
                File.Delete(file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Write($"Can't delete {file}: {ex.Message}"); }
    }
}

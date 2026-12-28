using System.ComponentModel;
using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;

namespace BoxInventory.Windows;

internal sealed record WindowsPackage(Version Version, long Size, byte[] Hash);

// Only fixed, application-authored descriptions may appear in a copied update report.
internal sealed class UpdateFailure(string message) : Exception(message);

internal static class WindowsInstaller
{
    private const string Handoff = "BOXINVENTORY_UPDATE_HANDOFF";
    private const string BadFile = "Файл не прошёл проверку размера, версии или SHA-256. Загрузите обновление ещё раз.";

    internal static string CurrentFile()
    {
        // Only single-file releases can replace themselves. Never replace dotnet.exe or a development apphost.
#pragma warning disable IL3000 // An empty Assembly.Location identifies a bundled assembly here.
        if (typeof(WindowsInstaller).Assembly.Location.Length != 0 || Environment.ProcessPath is not { } path
            || !MatchesVersion(path, AppUpdates.Installed) || File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
            throw new UnauthorizedAccessException();
#pragma warning restore IL3000
        return path;
    }

    private static bool MatchesVersion(string path, Version version)
    {
        var info = FileVersionInfo.GetVersionInfo(path);
        return info.OriginalFilename == "BoxInventory-Windows.dll" && info.ProductName == "Коробки"
            && info.FileMajorPart == version.Major && info.FileMinorPart == version.Minor
            && info.FileBuildPart == version.Build && info.FilePrivatePart == 0;
    }

    private static bool AllowedRedirect(Uri? uri) =>
        uri is { IsAbsoluteUri: true, IsDefaultPort: true, UserInfo.Length: 0, Fragment.Length: 0 }
        && uri.Scheme == "https" && uri.IdnHost is "release-assets.githubusercontent.com" or "objects.githubusercontent.com";

    private static async Task FetchAsync(HttpClient client, WindowsPackage package, Stream output,
        Action<int> progress, CancellationToken stop)
    {
        Uri address = new(AppUpdates.DownloadUrl(package.Version));
        for (int hop = 0; hop <= 3; hop++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, address);
            request.Headers.UserAgent.ParseAdd("BoxInventory-Windows");
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, stop);
            if (response.StatusCode is HttpStatusCode.Redirect or HttpStatusCode.MovedPermanently
                or HttpStatusCode.SeeOther or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect)
            {
                if (!AllowedRedirect(response.Headers.Location)) break;
                address = response.Headers.Location!;
                continue;
            }
            if (response.StatusCode != HttpStatusCode.OK)
                throw new HttpRequestException("GitHub release asset", null, response.StatusCode);
            if (response.Content.Headers.ContentLength is long length && length != package.Size)
                throw new UpdateFailure(BadFile);

            await using var input = await response.Content.ReadAsStreamAsync(stop);
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(stop);
            using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            byte[] buffer = new byte[128 * 1024];
            long received = 0;
            int last = 0;
            progress(0);
            while (true)
            {
                deadline.CancelAfter(TimeSpan.FromSeconds(45));
                int count;
                try { count = await input.ReadAsync(buffer, deadline.Token); }
                catch (IOException e) { throw new HttpRequestException("Interrupted download", e); }
                if (count == 0) break;
                received += count;
                if (received > package.Size) throw new UpdateFailure(BadFile);
                digest.AppendData(buffer, 0, count);
                await output.WriteAsync(buffer.AsMemory(0, count), stop);
                int percent = (int)(received * 100 / package.Size);
                if (percent > last) progress(last = percent);
            }
            if (received != package.Size || !digest.GetHashAndReset().AsSpan().SequenceEqual(package.Hash))
                throw new UpdateFailure(BadFile);
            await output.FlushAsync(stop);
            return;
        }
        throw new UpdateFailure("GitHub вернул неподтверждённую ссылку. Загрузка остановлена.");
    }

    private static string Backup(string file, Guid id) => file + "." + id.ToString("N") + ".backup";

    // Keep the staging file and backup beside the EXE so replacement stays on one volume.
    // The alternate-folder flow always creates a new file, never overwriting an existing application.
    internal static async Task ApplyAsync(HttpClient client, WindowsPackage package, string destination, bool replace,
        Action<int> progress, Action installing, Func<string, Guid, Task> restart, CancellationToken stop)
    {
        Guid id = Guid.NewGuid();
        string stage = destination + "." + id.ToString("N") + ".download";
        string backup = Backup(destination, id);
        var output = new FileStream(stage, FileMode.CreateNew, FileAccess.Write, FileShare.None,
            128 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
        try
        {
            await using (output)
                await FetchAsync(client, package, output, progress, stop);
            if (!MatchesVersion(stage, package.Version)) throw new UpdateFailure(BadFile);
            stop.ThrowIfCancellationRequested();
            installing();
            if (replace) File.Replace(stage, destination, backup);
            else File.Move(stage, destination);
            try
            {
                // Check the final bytes under a read lock. No write or rename may race process creation.
                await using var verified = new FileStream(destination, FileMode.Open, FileAccess.Read, FileShare.Read,
                    128 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
                if (verified.Length != package.Size ||
                    !(await SHA256.HashDataAsync(verified)).AsSpan().SequenceEqual(package.Hash))
                    throw new UpdateFailure(BadFile);
                await restart(destination, id);
            }
            catch
            {
                try
                {
                    // A loaded Windows image can be renamed, but overwriting another file
                    // directly from that image fails even when the child already exited.
                    File.Move(destination, stage);
                    if (replace) File.Move(backup, destination);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    throw new UpdateFailure(replace
                        ? "Не удалось вернуть прежний EXE. Его копия с расширением .backup находится в папке программы."
                        : "Новая копия не запустилась. Прежняя версия осталась на месте.");
                }
                throw;
            }
        }
        finally
        {
            TryDelete(stage);
        }
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    private static string Signal(Guid id) => @"Local\BoxInventory-" + id.ToString("N");

    internal static async Task RestartAsync(string path, Guid id)
    {
        // No shell, script or externally supplied executable path. The new process signals readiness
        // before the running instance releases its catalog and exits.
        try
        {
            using var ready = new EventWaitHandle(false, EventResetMode.ManualReset, Signal(id));
            var start = new ProcessStartInfo(path) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(path)! };
            start.Environment[Handoff] = $"{Environment.ProcessId}:{id:N}";
            using var child = Process.Start(start) ?? throw new InvalidOperationException();
            var timer = Stopwatch.StartNew();
            while (!ready.WaitOne(0))
            {
                if (child.HasExited || timer.Elapsed > TimeSpan.FromSeconds(45))
                    throw new InvalidOperationException();
                await Task.Delay(100);
            }
        }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            throw new UpdateFailure("Новая версия не запустилась. Прежняя версия сохранена. Проверьте разрешение на запуск.");
        }
    }

    internal static bool CompleteRestart()
    {
        if (Environment.GetEnvironmentVariable(Handoff) is not { } value) return true;
        Environment.SetEnvironmentVariable(Handoff, null);
        string[] fields = value.Split(':');
        if (fields.Length != 2 || !int.TryParse(fields[0], out int pid) ||
            !Guid.TryParseExact(fields[1], "N", out var id)) return true;
        try
        {
            using var ready = EventWaitHandle.OpenExisting(Signal(id));
            using var previous = Process.GetProcessById(pid);
            ready.Set();
            // The profile and mesh port must be released before we open them again.
            if (previous.WaitForExit(30000) && Environment.ProcessPath is { } path)
                TryDelete(Backup(path, id));
            return true;
        }
        catch (WaitHandleCannotBeOpenedException) { return false; } // Parent already rolled back.
        catch (Exception e) when (e is ArgumentException or Win32Exception or InvalidOperationException
            or IOException or UnauthorizedAccessException) { return false; }
    }
}

using Windows.Storage.Pickers;
using WinRT.Interop;

namespace NebulaReader.Services;

public partial class FilePickerService
{
    private partial Task<string?> PickBookFilePlatformAsync(CancellationToken ct) => Task.FromResult<string?>(null);
    private async partial Task<string?> PickFolderPlatformAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        var folderPicker = new FolderPicker
        {
            SuggestedStartLocation = PickerLocationId.DocumentsLibrary
        };
        folderPicker.FileTypeFilter.Add("*");

        var window = Application.Current?.Windows.FirstOrDefault()?.Handler?.PlatformView as Microsoft.UI.Xaml.Window;
        if (window != null)
        {
            var hwnd = WindowNative.GetWindowHandle(window);
            InitializeWithWindow.Initialize(folderPicker, hwnd);
        }

        var folder = await folderPicker.PickSingleFolderAsync().AsTask(ct);
        var path = folder?.Path;
        folder = null;
        folderPicker = null;
        ReleasePickerComProxies();
        return path;
    }

    private static void ReleasePickerComProxies()
    {
        // Liberar los proxies COM de pickerhost.exe mientras el bucle de mensajes STA sigue activo
        // evita que el hilo finalizador bloquee el cierre de la aplicación al salir.
        _ = Task.Run(async () =>
        {
            await Task.Delay(50).ConfigureAwait(false);
            if (AppLifetime.IsShuttingDown) return;
            GC.Collect();
            GC.WaitForPendingFinalizers();
        });
    }

    private partial Task<IReadOnlyList<string>> EnumerateBookFilesPlatformAsync(string folderPathOrUri, CancellationToken ct)
    {
        return Task.Run<IReadOnlyList<string>>(() =>
        {
            ct.ThrowIfCancellationRequested();
            if (!Directory.Exists(folderPathOrUri))
            {
                throw new DirectoryNotFoundException($"La carpeta no está disponible: {folderPathOrUri}");
            }

            return Directory
                .EnumerateFiles(folderPathOrUri, "*.*", new EnumerationOptions
                {
                    IgnoreInaccessible = false,
                    RecurseSubdirectories = true
                })
                .Where(path => IsSupportedBookFileName(Path.GetFileName(path)))
                .OrderBy(path => path, NaturalSortComparer.Instance)
                .ToArray();
        }, ct);
    }

    private async partial Task<bool> SaveBackupPlatformAsync(Stream source, string suggestedName, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var picker = new FileSavePicker
        {
            SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
            SuggestedFileName = suggestedName
        };
        picker.FileTypeChoices.Add("Respaldo JSON", [".json"]);
        var window = Application.Current?.Windows.FirstOrDefault()?.Handler?.PlatformView as Microsoft.UI.Xaml.Window;
        if (window != null)
            InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(window));
        var file = await picker.PickSaveFileAsync().AsTask(ct);
        if (file == null)
        {
            picker = null;
            ReleasePickerComProxies();
            return false;
        }
        using var bytes = new MemoryStream();
        if (source.CanSeek) source.Position = 0;
        await source.CopyToAsync(bytes, ct);
        await Windows.Storage.FileIO.WriteBytesAsync(file, bytes.ToArray()).AsTask(ct);
        file = null;
        picker = null;
        ReleasePickerComProxies();
        return true;
    }

    private async partial Task<bool> SaveTextDocumentPlatformAsync(string content, string suggestedName, string extension, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var isTxt = string.Equals(extension, ".txt", StringComparison.OrdinalIgnoreCase);
        var picker = new FileSavePicker
        {
            SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
            SuggestedFileName = suggestedName
        };
        if (isTxt)
            picker.FileTypeChoices.Add("Texto plano (.txt)", [".txt"]);
        else
            picker.FileTypeChoices.Add("Markdown (.md)", [".md"]);
        var window = Application.Current?.Windows.FirstOrDefault()?.Handler?.PlatformView as Microsoft.UI.Xaml.Window;
        if (window != null)
            InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(window));
        var file = await picker.PickSaveFileAsync().AsTask(ct);
        if (file == null)
        {
            picker = null;
            ReleasePickerComProxies();
            return false;
        }
        await Windows.Storage.FileIO.WriteTextAsync(file, content, Windows.Storage.Streams.UnicodeEncoding.Utf8).AsTask(ct);
        file = null;
        picker = null;
        ReleasePickerComProxies();
        return true;
    }
}

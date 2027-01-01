using Avalonia.Controls;
using Avalonia.Platform.Storage;

namespace LargeScreenClockRevived.Services;

public interface IFileDialogService
{
    Task<string?> OpenFileAsync(string title, IReadOnlyList<string> patterns, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<string>> OpenFilesAsync(string title, IReadOnlyList<string> patterns, CancellationToken cancellationToken = default);

    Task<string?> SaveFileAsync(string title, string suggestedFileName, IReadOnlyList<string> patterns, CancellationToken cancellationToken = default);
}

public sealed class AvaloniaFileDialogService : IFileDialogService
{
    private readonly Func<TopLevel?> _ownerProvider;

    public AvaloniaFileDialogService(Func<TopLevel?> ownerProvider)
    {
        _ownerProvider = ownerProvider;
    }

    public async Task<string?> OpenFileAsync(
        string title,
        IReadOnlyList<string> patterns,
        CancellationToken cancellationToken = default)
    {
        var files = await PickFilesAsync(title, patterns, allowMultiple: false, cancellationToken).ConfigureAwait(true);
        return files.Count == 0 ? null : files[0];
    }

    public Task<IReadOnlyList<string>> OpenFilesAsync(
        string title,
        IReadOnlyList<string> patterns,
        CancellationToken cancellationToken = default)
        => PickFilesAsync(title, patterns, allowMultiple: true, cancellationToken);

    private async Task<IReadOnlyList<string>> PickFilesAsync(
        string title,
        IReadOnlyList<string> patterns,
        bool allowMultiple,
        CancellationToken cancellationToken)
    {
        var owner = _ownerProvider();
        if (owner is null) return Array.Empty<string>();
        cancellationToken.ThrowIfCancellationRequested();

        var files = await owner.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = title,
            AllowMultiple = allowMultiple,
            FileTypeFilter = [CreateFileType(patterns)],
        });
        cancellationToken.ThrowIfCancellationRequested();

        var paths = new List<string>();
        foreach (var file in files)
        {
            var path = file.TryGetLocalPath();
            if (!string.IsNullOrWhiteSpace(path)) paths.Add(path);
        }

        return paths;
    }

    public async Task<string?> SaveFileAsync(
        string title,
        string suggestedFileName,
        IReadOnlyList<string> patterns,
        CancellationToken cancellationToken = default)
    {
        var owner = _ownerProvider();
        if (owner is null) return null;
        cancellationToken.ThrowIfCancellationRequested();

        var file = await owner.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = title,
            SuggestedFileName = suggestedFileName,
            FileTypeChoices = [CreateFileType(patterns)],
        });
        cancellationToken.ThrowIfCancellationRequested();
        return file?.TryGetLocalPath();
    }

    private static FilePickerFileType CreateFileType(IReadOnlyList<string> patterns)
        => new(patterns.Count > 0 ? "支持的文件" : "文件") { Patterns = patterns.ToList() };
}

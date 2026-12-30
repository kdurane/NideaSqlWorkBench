using NideaSqlWorkbench.Core.Text;

namespace NideaSqlWorkbench.Services;

/// <summary>A script as read from its file, and how it was encoded.</summary>
public sealed record ScriptText(string Text, FileEncoding Encoding);

/// <summary>Opening SQL scripts: asks about very big files and about the encoding of ones that aren't Unicode.</summary>
public static class ScriptFiles
{
    private const long LargeFile = 20 * 1024 * 1024;

    /// <summary>The file's text, or null if the user cancelled or it can't be read (they've been told).</summary>
    /// <param name="encoding">The encoding when already known (a tab reading its file again).</param>
    public static async Task<ScriptText?> OpenAsync(IDialogService dialogs, string path, string title = "Open SQL Script")
    {
        try
        {
            var size = new FileInfo(path).Length;
            if (size > LargeFile && !await dialogs.ConfirmAsync(title,
                    $"{Path.GetFileName(path)} is {ValueFormatter.FormatSize(size)}. The editor will be slow with a file this big.\n\n" +
                    "To run it without opening it, use Data Import/Restore (Administration), which reads it a piece at a time.", "Open anyway"))
                return null;
            var bytes = await File.ReadAllBytesAsync(path);
            var encoding = TextFile.Detect(bytes);
            if (encoding is null)
            {
                var choice = await dialogs.PickAsync(title,
                    $"{Path.GetFileName(path)} isn't in UTF-8, and nothing in it says which encoding it uses. Which is it? (It's saved in the same one.)",
                    [.. FileEncoding.Choices.Select(c => c.Label)]);
                if (choice is not { } i) return null;
                encoding = new FileEncoding(FileEncoding.Choices[i].Name, false);
            }
            return new ScriptText(TextFile.Decode(bytes, encoding), encoding);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            await dialogs.ShowErrorAsync(title, $"Couldn't read {path}:\n{e.Message}");
            return null;
        }
    }

    /// <summary>A file again, in the encoding it was opened with (or the one it has since been changed to).</summary>
    public static ScriptText Read(string path, FileEncoding known)
    {
        var bytes = File.ReadAllBytes(path);
        var encoding = TextFile.Detect(bytes) switch
        {
            // valid UTF-8 can also be plain ASCII: then it says nothing, and what the tab had holds
            { Name: "utf-8", Bom: false } when System.Text.Ascii.IsValid(bytes) && !known.Bom => known,
            { } found => found,
            null => known.Name == "utf-8" ? new FileEncoding(FileEncoding.Choices[0].Name, false) : known with { Bom = false },
        };
        return new ScriptText(TextFile.Decode(bytes, encoding), encoding);
    }
}

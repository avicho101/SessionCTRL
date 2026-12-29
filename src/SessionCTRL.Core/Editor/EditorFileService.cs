using System.Security.Cryptography;
using System.Text;

namespace SessionCTRL.Core.Editor;

public enum EditorFileProblem
{
    None,
    NotFound,
    AccessDenied,
    TooLarge,
    Binary,
    UnsupportedEncoding,
    ReadOnly,
    IoError,
}

public enum EditorTextEncoding
{
    Utf8,
    Utf8Bom,
    Utf16Le,
    Utf16Be,
    Latin1,
}

public enum EditorLineEnding
{
    Lf,
    CrLf,
    Cr,
}

/// <summary>Decoded text of an editor document plus the metadata needed to write it back unchanged.</summary>
public sealed record EditorFileContent(
    string Text,
    EditorTextEncoding Encoding,
    EditorLineEnding LineEnding,
    bool MixedLineEndings,
    long ByteSize,
    bool IsReadOnly,
    string Sha256);

public sealed record EditorFileLoadResult(EditorFileContent? Content, EditorFileProblem Problem, string? Error)
{
    public bool Success => Content != null && Problem == EditorFileProblem.None;
}

/// <summary>Snapshot used to notice that a file changed on disk since it was loaded or last saved.</summary>
public sealed record EditorFileStamp(DateTime LastWriteUtc, long Length, string Sha256);

public sealed class EditorFileException : Exception
{
    public EditorFileException(EditorFileProblem problem, string message) : base(message) { Problem = problem; }
    public EditorFileProblem Problem { get; }
}

/// <summary>
/// Safe text-file handling for the built-in editor: binary and size guards, encoding and line-ending detection,
/// decoding/normalisation, serialisation with the original encoding and line ending, external-change stamps and
/// atomic saves (temporary file in the same folder then replace). File content is never logged here.
/// </summary>
public static class EditorFileService
{
    /// <summary>Largest local file the editor opens. Binary and larger files are refused safely.</summary>
    public const int MaxLocalFileBytes = 5_000_000;

    /// <summary>Maximum bytes inspected when guessing whether a file is binary or detecting its encoding.</summary>
    public const int ProbeBytes = 8000;

    public static string EncodingLabel(EditorTextEncoding encoding) => encoding switch
    {
        EditorTextEncoding.Utf8Bom => "UTF-8 with BOM",
        EditorTextEncoding.Utf16Le => "UTF-16 LE",
        EditorTextEncoding.Utf16Be => "UTF-16 BE",
        EditorTextEncoding.Latin1 => "Latin-1",
        _ => "UTF-8",
    };

    public static string LineEndingLabel(EditorLineEnding lineEnding) => lineEnding switch
    {
        EditorLineEnding.CrLf => "CRLF",
        EditorLineEnding.Cr => "CR",
        _ => "LF",
    };

    /// <summary>Loads a local file for editing. Expected user problems are returned as a failed result, never thrown.</summary>
    public static EditorFileLoadResult Load(string path, int maxBytes = MaxLocalFileBytes)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(path)) return Fail(EditorFileProblem.NotFound, "No file was selected.");
            if (Directory.Exists(path)) return Fail(EditorFileProblem.AccessDenied, "That path is a folder, not a text file.");
            if (!File.Exists(path)) return Fail(EditorFileProblem.NotFound, "The file was not found. It may have been moved, renamed or deleted.");
            var info = new FileInfo(path);
            var name = info.Name;
            if (info.Length > maxBytes)
                return Fail(EditorFileProblem.TooLarge, $"\"{name}\" is {FormatSize(info.Length)}. The text editor opens files up to {FormatSize(maxBytes)}; open this file in its normal application instead.");
            var bytes = File.ReadAllBytes(path);
            if (bytes.Length > maxBytes)
                return Fail(EditorFileProblem.TooLarge, $"\"{name}\" is {FormatSize(bytes.Length)}. The text editor opens files up to {FormatSize(maxBytes)}.");
            var readOnly = (info.Attributes & FileAttributes.ReadOnly) != 0;
            return Decode(bytes, readOnly, maxBytes);
        }
        catch (UnauthorizedAccessException)
        {
            return Fail(EditorFileProblem.AccessDenied, "Access to this file was denied. Check the file's permissions or choose another file.");
        }
        catch (FileNotFoundException)
        {
            return Fail(EditorFileProblem.NotFound, "The file was not found. It may have been moved, renamed or deleted.");
        }
        catch (DirectoryNotFoundException)
        {
            return Fail(EditorFileProblem.NotFound, "The folder was not found.");
        }
        catch (IOException ex)
        {
            return Fail(EditorFileProblem.IoError, "The file could not be read: " + ex.Message);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or System.Security.SecurityException)
        {
            return Fail(EditorFileProblem.IoError, "The file path is not valid: " + ex.Message);
        }
    }

    /// <summary>Decodes raw file bytes with the editor's binary/size/encoding rules (also used for remote SFTP files).</summary>
    public static EditorFileLoadResult Decode(byte[] bytes, bool isReadOnly = false, int maxBytes = MaxLocalFileBytes)
    {
        if (bytes.Length > maxBytes)
            return Fail(EditorFileProblem.TooLarge, $"The file is {FormatSize(bytes.Length)}. The text editor opens files up to {FormatSize(maxBytes)}.");

        if (HasUtf32Bom(bytes))
            return Fail(EditorFileProblem.UnsupportedEncoding, "This file is UTF-32 encoded, which the text editor cannot save safely. Convert it to UTF-8 first.");

        var probe = bytes.AsSpan(0, Math.Min(bytes.Length, ProbeBytes));
        EditorTextEncoding encoding;
        string text;
        var utf16 = false;
        if (StartsWith(bytes, 0xEF, 0xBB, 0xBF))
        {
            encoding = EditorTextEncoding.Utf8Bom;
            text = Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
        }
        else if (StartsWith(bytes, 0xFF, 0xFE))
        {
            encoding = EditorTextEncoding.Utf16Le;
            utf16 = true;
            text = Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);
        }
        else if (StartsWith(bytes, 0xFE, 0xFF))
        {
            encoding = EditorTextEncoding.Utf16Be;
            utf16 = true;
            text = Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2);
        }
        else
        {
            if (LooksBinary(probe))
                return Fail(EditorFileProblem.Binary, "This looks like a binary file, not text. It was not opened so it can never be corrupted by the text editor.");
            try
            {
                text = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true).GetString(bytes);
                encoding = EditorTextEncoding.Utf8;
            }
            catch (DecoderFallbackException)
            {
                // Lossless single-byte fallback: every byte 0..255 round-trips on save.
                text = Encoding.Latin1.GetString(bytes);
                encoding = EditorTextEncoding.Latin1;
            }
        }

        // UTF-16 text containing NUL characters is not normal text either; let the caller decode only real text.
        if (utf16 && text.IndexOf('\0') >= 0)
            return Fail(EditorFileProblem.UnsupportedEncoding, "This UTF-16 file contains NUL characters and cannot be edited as plain text.");

        var normalized = NormalizeLineEndings(text, out var lineEnding, out var mixed);
        var sha = Convert.ToHexString(SHA256.HashData(bytes));
        return new EditorFileLoadResult(new EditorFileContent(normalized, encoding, lineEnding, mixed, bytes.Length, isReadOnly, sha), EditorFileProblem.None, null);
    }

    /// <summary>True when the sample looks like binary data: a NUL byte or many non-text control bytes.</summary>
    public static bool LooksBinary(ReadOnlySpan<byte> sample)
    {
        if (sample.Length == 0) return false;
        // UTF-16 BOMs are text even though the encoded body usually contains NUL bytes.
        if (sample.Length >= 2 && ((sample[0] == 0xFF && sample[1] == 0xFE) || (sample[0] == 0xFE && sample[1] == 0xFF))) return false;
        var control = 0;
        foreach (var b in sample)
        {
            if (b == 0) return true;
            if (b < 0x20 && b is not (byte)'\t' and not (byte)'\n' and not (byte)'\r' and not (byte)'\f' and not (byte)'\b') control++;
        }
        return control * 10 > sample.Length;
    }

    /// <summary>Converts all line endings to <c>\n</c> (what CodeMirror uses) and reports the dominant ending and mixes.</summary>
    public static string NormalizeLineEndings(string text, out EditorLineEnding lineEnding, out bool mixed)
    {
        var crlf = 0;
        var lf = 0;
        var cr = 0;
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == '\r')
            {
                if (i + 1 < text.Length && text[i + 1] == '\n') { crlf++; i++; }
                else cr++;
            }
            else if (text[i] == '\n') lf++;
        }
        var kinds = (crlf > 0 ? 1 : 0) + (lf > 0 ? 1 : 0) + (cr > 0 ? 1 : 0);
        mixed = kinds > 1;
        lineEnding = kinds == 0 ? EditorLineEnding.CrLf
            : crlf >= lf && crlf >= cr ? EditorLineEnding.CrLf
            : lf >= cr ? EditorLineEnding.Lf
            : EditorLineEnding.Cr;
        if (kinds == 0) return text;
        return text.Replace("\r\n", "\n").Replace('\r', '\n');
    }

    /// <summary>Applies the chosen line ending to normalised (<c>\n</c>) editor text.</summary>
    public static string ApplyLineEndings(string text, EditorLineEnding lineEnding)
    {
        var normalized = text.Replace("\r\n", "\n").Replace('\r', '\n');
        return lineEnding switch
        {
            EditorLineEnding.CrLf => normalized.Replace("\n", "\r\n"),
            EditorLineEnding.Cr => normalized.Replace("\n", "\r"),
            _ => normalized,
        };
    }

    /// <summary>Serialises editor text with the document's encoding and line ending, ready to write.</summary>
    public static byte[] Serialize(string text, EditorTextEncoding encoding, EditorLineEnding lineEnding)
    {
        var withEndings = ApplyLineEndings(text ?? "", lineEnding);
        return encoding switch
        {
            EditorTextEncoding.Utf8Bom => WithPreamble(new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), withEndings, new byte[] { 0xEF, 0xBB, 0xBF }),
            EditorTextEncoding.Utf16Le => WithPreamble(new UnicodeEncoding(bigEndian: false, byteOrderMark: false), withEndings, new byte[] { 0xFF, 0xFE }),
            EditorTextEncoding.Utf16Be => WithPreamble(new UnicodeEncoding(bigEndian: true, byteOrderMark: false), withEndings, new byte[] { 0xFE, 0xFF }),
            EditorTextEncoding.Latin1 => Encoding.Latin1.GetBytes(withEndings),
            _ => Encoding.UTF8.GetBytes(withEndings),
        };
    }

    private static byte[] WithPreamble(Encoding encoding, string text, byte[] preamble)
    {
        var body = encoding.GetBytes(text);
        var result = new byte[preamble.Length + body.Length];
        Buffer.BlockCopy(preamble, 0, result, 0, preamble.Length);
        Buffer.BlockCopy(body, 0, result, preamble.Length, body.Length);
        return result;
    }

    /// <summary>
    /// Saves bytes atomically: writes a temporary file in the same folder (flushed to disk), then replaces the
    /// target in one move. Read-only files and missing folders fail with a clear <see cref="EditorFileException"/>
    /// and leave the original untouched. No temporary file is left behind on failure.
    /// </summary>
    public static void SaveAtomic(string path, byte[] bytes)
    {
        if (string.IsNullOrWhiteSpace(path)) throw new EditorFileException(EditorFileProblem.IoError, "Choose a file name before saving.");
        string full;
        try { full = Path.GetFullPath(path); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        { throw new EditorFileException(EditorFileProblem.IoError, "The file name is not valid: " + ex.Message); }
        var dir = Path.GetDirectoryName(full);
        if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir))
            throw new EditorFileException(EditorFileProblem.NotFound, "The folder does not exist. Create it or choose another folder.");
        if (Directory.Exists(full))
            throw new EditorFileException(EditorFileProblem.IoError, "That path is a folder, not a file.");

        var isReadOnly = false;
        try
        {
            if (File.Exists(full)) isReadOnly = (File.GetAttributes(full) & FileAttributes.ReadOnly) != 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        if (isReadOnly)
            throw new EditorFileException(EditorFileProblem.ReadOnly, "The file is read-only. Use Save As to save a copy, or clear the Read-only attribute in File Explorer.");

        var temp = Path.Combine(dir, $".{Path.GetFileName(full)}.{Guid.NewGuid():N}.sessionctrl-tmp");
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, FileOptions.WriteThrough))
            {
                stream.Write(bytes, 0, bytes.Length);
                stream.Flush(flushToDisk: true);
            }
            if (File.Exists(full))
            {
                // Keep the existing folder entry's attributes where possible; File.Move(overwrite) replaces it atomically on the same volume.
                File.Move(temp, full, overwrite: true);
            }
            else
            {
                File.Move(temp, full);
            }
        }
        catch (UnauthorizedAccessException)
        {
            throw new EditorFileException(EditorFileProblem.AccessDenied, "Access was denied. The file or its folder may be read-only or protected; try Save As to another folder.");
        }
        catch (DirectoryNotFoundException)
        {
            throw new EditorFileException(EditorFileProblem.NotFound, "The folder does not exist. Create it or choose another folder.");
        }
        catch (IOException ex)
        {
            throw new EditorFileException(EditorFileProblem.IoError, "The file could not be saved: " + ex.Message);
        }
        finally
        {
            try { if (File.Exists(temp)) File.Delete(temp); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    /// <summary>Computes the current on-disk stamp (content SHA-256, length, write time) or null when unavailable.</summary>
    public static EditorFileStamp? TryStamp(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            var info = new FileInfo(path);
            var bytes = File.ReadAllBytes(path);
            return new EditorFileStamp(info.LastWriteTimeUtc, bytes.Length, Convert.ToHexString(SHA256.HashData(bytes)));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>True when the file is missing or its bytes differ from the recorded baseline.</summary>
    public static bool ChangedSince(string path, EditorFileStamp baseline)
    {
        var now = TryStamp(path);
        return now == null || !string.Equals(now.Sha256, baseline.Sha256, StringComparison.Ordinal);
    }

    public static bool ChangedSince(string path, EditorFileContent baseline) => ChangedSince(path, new EditorFileStamp(DateTime.MinValue, baseline.ByteSize, baseline.Sha256));

    public static string Sha256Hex(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));

    public static string FormatSize(long bytes)
    {
        if (bytes < 1024) return $"{bytes} B";
        if (bytes < 1024 * 1024) return $"{bytes / 1024.0:0.#} KB";
        return $"{bytes / (1024.0 * 1024.0):0.##} MB";
    }

    private static bool StartsWith(byte[] bytes, byte b0, byte b1, byte b2)
        => bytes.Length >= 3 && bytes[0] == b0 && bytes[1] == b1 && bytes[2] == b2;

    private static bool StartsWith(byte[] bytes, byte b0, byte b1)
        => bytes.Length >= 2 && bytes[0] == b0 && bytes[1] == b1;

    private static bool HasUtf32Bom(byte[] bytes)
        => bytes.Length >= 4 && ((bytes[0] == 0xFF && bytes[1] == 0xFE && bytes[2] == 0x00 && bytes[3] == 0x00) ||
                                 (bytes[0] == 0x00 && bytes[1] == 0x00 && bytes[2] == 0xFE && bytes[3] == 0xFF));

    private static EditorFileLoadResult Fail(EditorFileProblem problem, string error) => new(null, problem, error);
}

namespace JobHunter.Application.Cvs;

public static class CvUploadRules
{
    public const long MaxBytes = 5 * 1024 * 1024;
    public const int MaxCvsPerUser = 10;

    private const string PdfMime = "application/pdf";
    private const string DocxMime = "application/vnd.openxmlformats-officedocument.wordprocessingml.document";

    /// <summary>Returns the normalized extension (".pdf"/".docx") or an error message.</summary>
    public static (string? Extension, string? Error) Validate(string fileName, string? contentType, long length, ReadOnlySpan<byte> header)
    {
        if (length <= 0) return (null, "The file is empty.");
        if (length > MaxBytes) return (null, $"The file is larger than {MaxBytes / 1024 / 1024} MB.");

        var ext = Path.GetExtension(fileName ?? "").ToLowerInvariant();
        var mime = (contentType ?? "").ToLowerInvariant();

        switch (ext)
        {
            case ".pdf":
                if (mime != PdfMime) return (null, "Content type does not match a PDF file.");
                if (!header.StartsWith("%PDF"u8)) return (null, "The file is not a valid PDF.");
                return (ext, null);
            case ".docx":
                if (mime != DocxMime) return (null, "Content type does not match a DOCX file.");
                if (!header.StartsWith("PK\x03\x04"u8)) return (null, "The file is not a valid DOCX.");
                return (ext, null);
            default:
                return (null, "Only PDF and DOCX files are allowed.");
        }
    }

    public static string SafeDisplayName(string fileName)
    {
        var name = Path.GetFileName(fileName ?? "cv");
        foreach (var c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '_');
        return name.Length > 200 ? name[^200..] : name;
    }
}

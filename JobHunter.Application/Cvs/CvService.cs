using System.Text.Json;
using JobHunter.Application.Abstractions;
using JobHunter.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace JobHunter.Application.Cvs;

public record CvUploadResult(bool Success, string? Error = null, int? CvId = null, string? Warning = null);

public class CvService(
    IAppDbContext db,
    ICvFileStorage storage,
    ICvTextExtractor extractor,
    ICvParser parser,
    ILogger<CvService> logger)
{
    public Task<List<UserCV>> ListAsync(string userId, CancellationToken ct = default) =>
        db.UserCVs.AsNoTracking().Include(c => c.Profile)
            .Where(c => c.UserId == userId).OrderByDescending(c => c.UploadedAt).ToListAsync(ct);

    public Task<UserCV?> GetAsync(string userId, int id, CancellationToken ct = default) =>
        db.UserCVs.AsNoTracking().Include(c => c.Profile)
            .FirstOrDefaultAsync(c => c.Id == id && c.UserId == userId, ct);

    public static CvData? ReadData(CVProfile? profile)
    {
        if (profile is null) return null;
        try { return JsonSerializer.Deserialize<CvData>(profile.ExtractedDataJson, new JsonSerializerOptions(JsonSerializerDefaults.Web)); }
        catch (JsonException) { return null; }
    }

    public async Task<CvUploadResult> UploadAsync(
        string userId, string fileName, string? contentType, Stream content, CancellationToken ct = default)
    {
        // Buffer with a hard cap so a lying Content-Length cannot exhaust memory.
        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        int read;
        while ((read = await content.ReadAsync(chunk, ct)) > 0)
        {
            buffer.Write(chunk, 0, read);
            if (buffer.Length > CvUploadRules.MaxBytes)
                return new(false, $"The file is larger than {CvUploadRules.MaxBytes / 1024 / 1024} MB.");
        }

        var header = buffer.GetBuffer().AsMemory(0, (int)Math.Min(8, buffer.Length));
        var (ext, error) = CvUploadRules.Validate(fileName, contentType, buffer.Length, header.Span);
        if (error is not null) return new(false, error);

        if (await db.UserCVs.CountAsync(c => c.UserId == userId, ct) >= CvUploadRules.MaxCvsPerUser)
            return new(false, $"You can keep at most {CvUploadRules.MaxCvsPerUser} CVs. Delete an old one first.");

        buffer.Position = 0;
        var path = await storage.SaveAsync(userId, buffer, ext!, ct);

        // A new upload becomes the active version; older versions are kept.
        var active = await db.UserCVs.Where(c => c.UserId == userId && c.IsActive).ToListAsync(ct);
        foreach (var a in active) a.IsActive = false;

        var cv = new UserCV
        {
            UserId = userId,
            FileName = CvUploadRules.SafeDisplayName(fileName),
            FilePath = path,
            FileType = ext == ".pdf" ? "pdf" : "docx",
            IsActive = true
        };
        db.UserCVs.Add(cv);
        await db.SaveChangesAsync(ct);

        var warning = await TryParseAsync(cv, ct);
        return new(true, null, cv.Id, warning);
    }

    /// <summary>Parses the CV and stores the profile. Returns a warning message on failure (the CV is kept).</summary>
    public async Task<string?> TryParseAsync(UserCV cv, CancellationToken ct = default)
    {
        try
        {
            string text;
            using (var stream = storage.Open(cv.FilePath))
                text = extractor.ExtractText(stream, "." + cv.FileType);

            var data = await parser.ParseAsync(text, ct);
            var profile = await db.CVProfiles.FirstOrDefaultAsync(p => p.UserCVId == cv.Id, ct);
            if (profile is null) db.CVProfiles.Add(profile = new CVProfile { UserCVId = cv.Id });

            profile.FullName = data.FullName;
            profile.Email = data.Email;
            profile.Phone = data.Phone;
            profile.TotalExperienceYears = data.TotalExperienceYears;
            profile.ExtractedDataJson = JsonSerializer.Serialize(data, new JsonSerializerOptions(JsonSerializerDefaults.Web));
            profile.ParsedAt = DateTime.UtcNow;
            await db.SaveChangesAsync(ct);
            return null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Log the type only: exception messages could echo CV content.
            logger.LogWarning("CV {CvId} could not be parsed ({ErrorType})", cv.Id, ex.GetType().Name);
            return ex is InvalidOperationException ? ex.Message : "The CV could not be analyzed. You can retry later.";
        }
    }

    public async Task<string?> ReparseAsync(string userId, int id, CancellationToken ct = default)
    {
        var cv = await db.UserCVs.FirstOrDefaultAsync(c => c.Id == id && c.UserId == userId, ct);
        return cv is null ? "CV not found." : await TryParseAsync(cv, ct);
    }

    public async Task<bool> ActivateAsync(string userId, int id, CancellationToken ct = default)
    {
        var cvs = await db.UserCVs.Where(c => c.UserId == userId).ToListAsync(ct);
        var target = cvs.FirstOrDefault(c => c.Id == id);
        if (target is null) return false;
        foreach (var c in cvs) c.IsActive = c.Id == id;
        await db.SaveChangesAsync(ct);
        return true;
    }

    public async Task<bool> DeleteAsync(string userId, int id, CancellationToken ct = default)
    {
        var cv = await db.UserCVs.FirstOrDefaultAsync(c => c.Id == id && c.UserId == userId, ct);
        if (cv is null) return false;
        try
        {
            db.UserCVs.Remove(cv);
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            return false; // referenced by match results (later phases)
        }
        storage.Delete(cv.FilePath);
        return true;
    }

    /// <summary>Opens a CV file only if it belongs to the user.</summary>
    public async Task<(Stream Stream, string FileName, string ContentType)?> OpenAsync(string userId, int id, CancellationToken ct = default)
    {
        var cv = await GetAsync(userId, id, ct);
        if (cv is null) return null;
        var mime = cv.FileType == "pdf" ? "application/pdf"
            : "application/vnd.openxmlformats-officedocument.wordprocessingml.document";
        return (storage.Open(cv.FilePath), cv.FileName, mime);
    }
}

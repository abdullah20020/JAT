using JobHunter.Application.Cvs;
using Xunit;

namespace JobHunter.Tests;

public class CvUploadRulesTests
{
    private const string Docx = "application/vnd.openxmlformats-officedocument.wordprocessingml.document";

    [Fact]
    public void Accepts_valid_pdf()
    {
        var (ext, err) = CvUploadRules.Validate("cv.PDF", "application/pdf", 1000, "%PDF-1.7"u8);
        Assert.Null(err);
        Assert.Equal(".pdf", ext);
    }

    [Fact]
    public void Accepts_valid_docx()
    {
        var (ext, err) = CvUploadRules.Validate("cv.docx", Docx, 1000, "PK\x03\x04rest"u8);
        Assert.Null(err);
        Assert.Equal(".docx", ext);
    }

    [Theory]
    [InlineData("cv.exe", "application/pdf", 1000)]
    [InlineData("cv.pdf", "text/html", 1000)]
    [InlineData("cv.pdf", "application/pdf", 0)]
    [InlineData("cv.pdf", "application/pdf", CvUploadRules.MaxBytes + 1)]
    public void Rejects_invalid_files(string name, string mime, long length)
    {
        var (_, err) = CvUploadRules.Validate(name, mime, length, "%PDF"u8);
        Assert.NotNull(err);
    }

    [Fact]
    public void Rejects_pdf_extension_with_wrong_content()
    {
        var (_, err) = CvUploadRules.Validate("cv.pdf", "application/pdf", 1000, "MZ\x90\x00"u8);
        Assert.NotNull(err);
    }
}

public class CvParserTests
{
    [Fact]
    public void Deserialize_handles_code_fences_and_normalizes()
    {
        var raw = "```json\n{\"fullName\":\" Jane \",\"skills\":[\"C#\",\"c#\",\"\"],\"totalExperienceYears\":\"7.26\"}\n```";
        var d = CvParser.Normalize(CvParser.Deserialize(raw));
        Assert.Equal("Jane", d.FullName);
        Assert.Single(d.Skills);
        Assert.Equal(7.3m, d.TotalExperienceYears);
    }

    [Fact]
    public void Deserialize_rejects_non_json()
    {
        Assert.Throws<InvalidOperationException>(() => CvParser.Deserialize("sorry, I cannot"));
    }

    [Fact]
    public void Normalize_clamps_experience()
    {
        var d = CvParser.Normalize(new CvData { TotalExperienceYears = 500 });
        Assert.Equal(60m, d.TotalExperienceYears);
    }
}

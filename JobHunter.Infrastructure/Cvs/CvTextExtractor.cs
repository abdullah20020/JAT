using System.Text;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using JobHunter.Application.Cvs;
using UglyToad.PdfPig;

namespace JobHunter.Infrastructure.Cvs;

public class CvTextExtractor : ICvTextExtractor
{
    private const int MaxPdfPages = 30;

    public string ExtractText(Stream content, string extension) => extension switch
    {
        ".pdf" => FromPdf(content),
        ".docx" => FromDocx(content),
        _ => throw new InvalidOperationException("Unsupported file type.")
    };

    private static string FromPdf(Stream s)
    {
        try
        {
            using var doc = PdfDocument.Open(s);
            var sb = new StringBuilder();
            foreach (var page in doc.GetPages().Take(MaxPdfPages))
                sb.AppendLine(page.Text);
            return sb.ToString();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw new InvalidOperationException("The PDF could not be read.");
        }
    }

    private static string FromDocx(Stream s)
    {
        try
        {
            using var doc = WordprocessingDocument.Open(s, false);
            var body = doc.MainDocumentPart?.Document?.Body;
            if (body is null) return "";
            var sb = new StringBuilder();
            foreach (var p in body.Descendants<Paragraph>())
                sb.AppendLine(p.InnerText);
            return sb.ToString();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw new InvalidOperationException("The DOCX could not be read.");
        }
    }
}

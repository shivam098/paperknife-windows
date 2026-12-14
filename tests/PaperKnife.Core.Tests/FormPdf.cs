using System.Text;

namespace PaperKnife.Core.Tests;

/// <summary>A form XObject of a <see cref="FormPdf"/> document.</summary>
/// <param name="Content">What it draws.</param>
/// <param name="Entries">More entries of its dictionary, such as /Matrix or /Group.</param>
/// <param name="Resources">Its /Resources; by default the font /F1 and, by name, the forms after it.</param>
/// <param name="BBox">Its bounding box, which clips what it draws.</param>
internal sealed record FormXObject(string Content, string Entries = "", string? Resources = null, string BBox = "0 0 612 792");

/// <summary>
/// Hand-written PDFs (Latin-1) that draw text in form XObjects, as PDFs printed to a new PDF do:
/// some programs put each whole page in one. Pages name the forms /Fm1, /Fm2 and so on, in the
/// order given, and have the fonts /F1, Helvetica, and /F2, Helvetica-Bold. Fonts that aren't
/// embedded are drawn with whatever font each system substitutes; Helvetica's substitutes are close
/// enough everywhere for the conformance corpus, while Android draws Courier with taller letters.
/// </summary>
internal static class FormPdf
{
    /// <summary>
    /// A page as PDFium writes one it puts in a form XObject: an empty text object, then the form.
    /// </summary>
    public const string PrintedPage = "q BT 36 806.4 Td ET Q q 1 0 0 1 0 0 cm /Fm1 Do Q\n";

    /// <summary>The form of <see cref="PrintedPage"/>: <see cref="RawPdf.BaseContent"/>, and a red box its bounding box cuts in half.</summary>
    public static readonly FormXObject PrintedForm = new(RawPdf.BaseContent + "0.86 0.16 0.16 rg 300 300 200 100 re f\n", BBox: "0 0 400 792");

    public static PdfSnapshot SinglePage(string content, params IReadOnlyList<FormXObject> forms) => Build([content], forms);

    public static PdfSnapshot Build(IReadOnlyList<string> pages, params IReadOnlyList<FormXObject> forms)
    {
        // Objects 1 to 4 are the catalog, the page tree and the fonts; the forms follow, then the pages.
        const int FirstForm = 5;
        var objects = new List<string>
        {
            "<< /Type /Catalog /Pages 2 0 R >>",
            string.Empty,
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>",
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica-Bold /Encoding /WinAnsiEncoding >>",
        };

        string Forms(int first) => string.Join(' ', Enumerable.Range(first, forms.Count - first).Select(i => $"/Fm{i + 1} {FirstForm + i} 0 R"));
        for (var i = 0; i < forms.Count; i++)
        {
            var form = forms[i];
            var resources = form.Resources ?? $"<< /Font << /F1 3 0 R >> /XObject << {Forms(i + 1)} >> >>";
            objects.Add(
                $"<< /Type /XObject /Subtype /Form /BBox [{form.BBox}] {form.Entries} /Resources {resources} " +
                $"/Length {Encoding.Latin1.GetByteCount(form.Content)} >>\nstream\n{form.Content}\nendstream");
        }

        var kids = new List<int>();
        foreach (var content in pages)
        {
            kids.Add(objects.Count + 1);
            objects.Add(
                $"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents {objects.Count + 2} 0 R " +
                $"/Resources << /Font << /F1 3 0 R /F2 4 0 R >> /XObject << {Forms(0)} >> >> >>");
            objects.Add(RawPdf.Stream(content));
        }

        objects[1] = $"<< /Type /Pages /Kids [{string.Join(' ', kids.Select(k => $"{k} 0 R"))}] /Count {kids.Count} >>";
        return RawPdf.WriteWithTable(objects);
    }
}

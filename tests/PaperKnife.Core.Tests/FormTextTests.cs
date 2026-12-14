using System.Text;
using PaperKnife.Core.Content;
using PaperKnife.Core.Editing;
using PaperKnife.Core.Syntax;

namespace PaperKnife.Core.Tests;

/// <summary>
/// Text drawn by form XObjects, as in PDFs printed to a new PDF, some of which put each whole page
/// in one: PaperKnife reads it, and edits it by moving the form's content onto the page first.
/// </summary>
public sealed class FormTextTests
{
    /// <summary>A page that draws <see cref="ScaledForm"/> at half size.</summary>
    internal const string ScaledPage = "q 0.5 0 0 0.5 100 50 cm /Fm1 Do Q\n";

    /// <summary>The text of <see cref="ScaledForm"/> as the page draws it: 12 points at (146, 415).</summary>
    internal const string SameTextOnThePage = "BT /F1 12 Tf 146 415 Td (Hello World) Tj ET\n";

    /// <summary>The page text of <see cref="ReplaceText_OnThePagesOwnText_LeavesItsFormXObjectsAlone"/>, before a printed form.</summary>
    internal const string PageTextThenForm = "BT /F1 12 Tf 72 760 Td (Page text) Tj ET /Fm1 Do\n";

    /// <summary>A page that draws the <see cref="TwoFormsOnOneLine"/>.</summary>
    internal const string TwoFormsPage = "/Fm1 Do /Fm2 Do\n";

    private const int AllPermissions = -4;

    /// <summary>Two forms that draw a word each, on one line, a space apart.</summary>
    internal static readonly FormXObject[] TwoFormsOnOneLine =
    [
        new("BT /F1 12 Tf 72 700 Td (Hello) Tj ET\n"),
        new("BT /F1 12 Tf 102.672 700 Td (World) Tj ET\n"),
    ];

    /// <summary>"Hello World" at 24 points, moved by the form's matrix.</summary>
    internal static readonly FormXObject ScaledForm = new("BT /F1 24 Tf 72 700 Td (Hello World) Tj ET\n", "/Matrix [1 0 0 1 20 30]");

    /// <summary>Two forms, one inside the other, each moved and scaled, drawing "Hello World" at 12 points at (151, 370).</summary>
    internal static readonly FormXObject[] NestedForms =
    [
        new("q 1 0 0 1 10 10 cm /Fm2 Do Q\n", "/Matrix [1 0 0 1 20 30]"),
        new("BT /F1 12 Tf 36 300 Td (Hello World) Tj ET\n", "/Matrix [2 0 0 2 0 0]"),
    ];

    /// <summary>A form whose /F1 is Helvetica-Bold, while the page's /F1 is Helvetica.</summary>
    internal static readonly FormXObject FormWithItsOwnF1 = new("BT /F1 24 Tf 72 700 Td (Hello World) Tj ET\n", Resources: "<< /Font << /F1 4 0 R >> >>");

    /// <summary>
    /// A form, moved down, that leaves two graphics states saved, with its scaling and its color:
    /// PDFium restores both, and the form's move, when the form ends, and on the page all three
    /// must end there too.
    /// </summary>
    internal static readonly FormXObject FormLeavingStatesSaved = new(
        "q 2 0 0 2 0 0 cm q 0 0 1 rg BT /F1 12 Tf 36 350 Td (Hello World) Tj ET\n", "/Matrix [1 0 0 1 0 -100]");

    [Fact]
    public void TextRuns_IncludeTextInFormXObjects_WhereThePageDrawsIt()
    {
        using var inForm = DocumentSession.FromSnapshot(FormPdf.SinglePage(ScaledPage, ScaledForm));
        using var onPage = DocumentSession.FromSnapshot(RawPdf.SinglePage(SameTextOnThePage));

        var run = Assert.Single(inForm.GetTextRuns(0));
        var expected = Assert.Single(onPage.GetTextRuns(0));

        Assert.Equal("Hello World", run.Text);
        Assert.Equal(expected.FontSize, run.FontSize, 0.01f);
        AssertSameBounds(expected.Bounds, run.Bounds);
        Assert.Equal("Hello World", inForm.HitTestText(0, 612, 792, 150, 792 - 418)?.Text);
    }

    [Fact]
    public void TextRuns_KeepTheTextOfTwoFormXObjectsApart()
    {
        // "World" starts a space after "Hello" (2278 + 278 units at 12 points), but in the next form.
        using var session = DocumentSession.FromSnapshot(FormPdf.SinglePage(TwoFormsPage, TwoFormsOnOneLine));

        Assert.Equal(["Hello", "World"], session.GetTextRuns(0).Select(r => r.Text));
    }

    [Fact]
    public void ReplaceText_InFormXObject_MovesItsContentOntoThePage_InOneStep()
    {
        using var session = DocumentSession.FromSnapshot(FormPdf.SinglePage(FormPdf.PrintedPage, FormPdf.PrintedForm));
        var original = session.CurrentSnapshot;
        var other = Find(session, "This line must not move");

        var result = session.ReplaceText(0, Find(session, "Hello World").ObjectIndex, "Hello PaperKnife");

        Assert.Equal(EditStatus.Applied, result.Status);
        Assert.Equal([FormUnwrap.MovedDetail], result.Details);
        Assert.Equal("Hello PaperKnife", result.TextRun?.Text);
        Assert.True(session.CurrentSnapshot.Span.StartsWith(original.Span));
        Assert.DoesNotContain("/Fm1 Do", PageContent(session, 0), StringComparison.Ordinal);
        Assert.Equal(other.Bounds, Find(session, "This line must not move").Bounds);

        Assert.True(session.Undo());
        Assert.Same(original, session.CurrentSnapshot);
        Assert.False(session.IsModified);
        Assert.False(session.CanUndo);
        Assert.True(session.Redo());
        Assert.Equal("Hello PaperKnife", Find(session, "Hello PaperKnife").Text);
    }

    [Fact]
    public void ReplaceText_InNestedFormXObjects_Applies()
    {
        using var session = DocumentSession.FromSnapshot(FormPdf.SinglePage(ScaledPage, NestedForms));
        var before = Find(session, "Hello World");

        // No letter of either text goes below the baseline, so the bottoms show where the baselines are.
        var result = session.ReplaceText(0, before.ObjectIndex, "Hello Nested World");

        Assert.Equal(EditStatus.Applied, result.Status);
        Assert.Equal(before.FontSize, result.TextRun!.FontSize, 0.01f);
        Assert.Equal(before.Bounds.Left, result.TextRun.Bounds.Left, 0.01f);
        Assert.Equal(before.Bounds.Bottom, result.TextRun.Bounds.Bottom, 0.01f);
    }

    [Fact]
    public void ReplaceText_InFormXObjectSharedWithAnotherPage_LeavesTheOtherPageAlone()
    {
        using var session = DocumentSession.FromSnapshot(FormPdf.Build([FormPdf.PrintedPage, FormPdf.PrintedPage], FormPdf.PrintedForm));
        var otherPage = session.GetTextRuns(1);

        var result = session.ReplaceText(0, Find(session, "Hello World").ObjectIndex, "Hello PaperKnife");

        Assert.Equal(EditStatus.Applied, result.Status);
        Assert.Equal(otherPage, session.GetTextRuns(1));
        Assert.Contains("/Fm1 Do", PageContent(session, 1), StringComparison.Ordinal);
    }

    [Fact]
    public void ReplaceText_InFormXObject_KeepsTheFormsOwnResources()
    {
        using var session = DocumentSession.FromSnapshot(FormPdf.SinglePage(PageTextThenForm, FormWithItsOwnF1));

        var result = session.ReplaceText(0, Find(session, "Hello World").ObjectIndex, "Hello PaperKnife");

        Assert.Equal(EditStatus.Applied, result.Status);
        Assert.Equal("Helvetica-Bold", result.TextRun?.FontName);
        Assert.Equal("Helvetica", Find(session, "Page text").FontName);
    }

    [Fact]
    public void ReplaceText_InFormXObjectThatLeavesStatesSaved_KeepsTheRestOfThePage()
    {
        using var session = DocumentSession.FromSnapshot(FormPdf.SinglePage(
            "/Fm1 Do BT /F1 12 Tf 72 100 Td (After the form) Tj ET\n", FormLeavingStatesSaved));
        var after = Find(session, "After the form");

        var result = session.ReplaceText(0, Find(session, "Hello World").ObjectIndex, "Hello PaperKnife");

        Assert.Equal(EditStatus.Applied, result.Status);
        Assert.Equal(after.Bounds, Find(session, "After the form").Bounds);
    }

    [Fact]
    public void ReplaceText_InFormXObject_ThroughPdfiumsPageRewrite_Applies()
    {
        using var session = DocumentSession.FromSnapshot(FormPdf.SinglePage(FormPdf.PrintedPage, new FormXObject(RawPdf.BaseContent)));
        session.UseContentEditing = false;
        var original = session.CurrentSnapshot;

        var result = session.ReplaceText(0, Find(session, "Hello World").ObjectIndex, "Hello PaperKnife");

        Assert.Equal(EditStatus.Applied, result.Status);
        Assert.Equal([FormUnwrap.MovedDetail], result.Details);
        Assert.True(session.Undo());
        Assert.Same(original, session.CurrentSnapshot);
    }

    [Fact]
    public void FindTextRun_AcrossUndoAndRedoOfAnEditInAForm_FindsTheEditedLine()
    {
        using var session = DocumentSession.FromSnapshot(FormPdf.SinglePage(FormPdf.PrintedPage, FormPdf.PrintedForm));
        var edited = session.ReplaceText(0, Find(session, "This line must not move").ObjectIndex, "This line moved").TextRun!;

        // Moving the form onto the page numbered its objects anew: the edited line's index now names another line.
        Assert.True(session.Undo());
        Assert.NotEqual("This line must not move", session.GetTextRun(0, edited.ObjectIndex)?.Text);
        var original = session.FindTextRun(0, edited);
        Assert.Equal("This line must not move", original?.Text);

        Assert.True(session.Redo());
        Assert.Equal("This line moved", session.FindTextRun(0, original!)?.Text);
    }

    [Fact]
    public void ReplaceText_OnThePagesOwnText_LeavesItsFormXObjectsAlone()
    {
        using var session = DocumentSession.FromSnapshot(FormPdf.SinglePage(PageTextThenForm, FormPdf.PrintedForm));
        var inForm = Find(session, "Hello World");

        var result = session.ReplaceText(0, Find(session, "Page text").ObjectIndex, "Page text, edited");

        Assert.Equal(EditStatus.Applied, result.Status);
        Assert.Empty(result.Details);
        Assert.Contains("/Fm1 Do", PageContent(session, 0), StringComparison.Ordinal);
        Assert.Equal(inForm, Find(session, "Hello World"));
    }

    [Theory]
    [InlineData("/Group << /S /Transparency >>", RawPdf.BaseContent, FormUnwrap.UnsupportedMessage)]
    [InlineData("/OC << /Type /OCG /Name (Layer) >>", RawPdf.BaseContent, FormUnwrap.UnsupportedMessage)]
    [InlineData("/StructParents 0", RawPdf.BaseContent, FormUnwrap.UnsupportedMessage)]
    [InlineData("", "Q " + RawPdf.BaseContent, FormUnwrap.UnreadableMessage)] // restores a state it didn't save
    [InlineData("", "/Span BMC " + RawPdf.BaseContent, FormUnwrap.UnreadableMessage)] // leaves marked content open
    public void ReplaceText_InFormXObjectPaperKnifeCannotTakeApart_IsRefused(string entries, string content, string message)
    {
        using var session = DocumentSession.FromSnapshot(FormPdf.SinglePage(FormPdf.PrintedPage, new FormXObject(content, entries)));
        var original = session.CurrentSnapshot;
        var version = session.Version;

        var result = session.ReplaceText(0, Find(session, "Hello World").ObjectIndex, "Hello PaperKnife");

        AssertRefused(session, original, version, result, message);
    }

    [Fact]
    public void ReplaceText_InFormXObjectOfEncryptedPdf_IsRefused()
    {
        using var session = DocumentSession.FromSnapshot(EncryptedPdf.SinglePage("/Fm1 Do\n", AllPermissions, revision: 3, form: RawPdf.BaseContent));
        var original = session.CurrentSnapshot;
        var version = session.Version;

        var result = session.ReplaceText(0, Find(session, "Hello World").ObjectIndex, "Hello PaperKnife");

        AssertRefused(session, original, version, result, FormUnwrap.EncryptedMessage);
    }

    /// <summary>The edit was refused and left the document exactly as it was.</summary>
    private static void AssertRefused(DocumentSession session, PdfSnapshot original, int version, EditResult result, string message)
    {
        Assert.Equal(EditStatus.Rejected, result.Status);
        Assert.Equal(EditRejection.PageNotEditable, result.Rejection);
        Assert.Equal(message, result.Message);
        Assert.Same(original, session.CurrentSnapshot);
        Assert.Equal(version, session.Version);
        Assert.False(session.CanUndo);
        Assert.Contains(session.GetTextRuns(0), r => r.Text == "Hello World");
    }

    private static void AssertSameBounds(PdfRect expected, PdfRect actual)
    {
        Assert.Equal(expected.Left, actual.Left, 0.01f);
        Assert.Equal(expected.Bottom, actual.Bottom, 0.01f);
        Assert.Equal(expected.Right, actual.Right, 0.01f);
        Assert.Equal(expected.Top, actual.Top, 0.01f);
    }

    /// <summary>A page's content, decoded.</summary>
    private static string PageContent(DocumentSession session, int page)
    {
        var file = PdfFile.TryOpen(session.CurrentSnapshot.Memory, out _)!;
        return Encoding.Latin1.GetString(ContentPage.TryLoad(file, file.GetPages()!, page)!.Content);
    }

    private static PdfTextRun Find(DocumentSession session, string text) =>
        session.GetTextRuns(0).Single(r => TextEquivalence.AreEquivalent(r.Text, text));
}

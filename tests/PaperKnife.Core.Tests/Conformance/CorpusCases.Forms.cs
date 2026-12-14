namespace PaperKnife.Core.Tests.Conformance;

internal static partial class CorpusCases
{
    private const string FormsGuard =
        "PaperKnife read only the text a page draws itself, so text in form XObjects, such as whole pages of PDFs printed to a new PDF by PDFium, couldn't be selected or edited (v0.6.0).";

    /// <summary>Text drawn by form XObjects (FormTextTests).</summary>
    private static CorpusCase[] FormCases =>
    [
        new(
            "forms-text-read-where-drawn",
            "Text in a form XObject that the page draws moved and at half size reads as one run where it appears: 12 points at (146, 415), as in forms-text-drawn-on-the-page.",
            FormsGuard,
            () => FormPdf.SinglePage(FormTextTests.ScaledPage, FormTextTests.ScaledForm),
            []),

        new(
            "forms-text-drawn-on-the-page",
            "The text of forms-text-read-where-drawn drawn by the page itself, for comparing.",
            FormsGuard,
            () => RawPdf.SinglePage(FormTextTests.SameTextOnThePage),
            []),

        new(
            "forms-runs-kept-apart",
            "A word in one form XObject and a word in the next, on one line a space apart, read as two runs, not one.",
            "One edit can't change text in two places, so a run must not join the text of two forms (v0.6.0).",
            () => FormPdf.SinglePage(FormTextTests.TwoFormsPage, FormTextTests.TwoFormsOnOneLine),
            []),

        new(
            "forms-edit-printed-page",
            "Editing a line of a page that PDFium put in a form XObject applies, with the form's content moved onto the page first, appended to the file; undo restores the file and redo the edit.",
            FormsGuard + " The form's content must be drawn as before, clipped to its bounding box, and the edit undone in one step.",
            () => FormPdf.SinglePage(FormPdf.PrintedPage, FormPdf.PrintedForm),
            [Replace("Hello World", "Hello PaperKnife"), Undo(), Redo()]),

        new(
            "forms-edit-nested",
            "Editing text in a form XObject inside another, each moved and scaled, applies, with both forms' content moved onto the page.",
            FormsGuard + " Forms inside forms must be moved onto the page one at a time, keeping where they draw.",
            () => FormPdf.SinglePage(FormTextTests.ScaledPage, FormTextTests.NestedForms),
            [Replace("Hello World", "Hello Nested World")]),

        new(
            "forms-edit-shared-with-another-page",
            "Editing text in a form XObject that two pages draw changes the first page only; the second still draws the form.",
            FormsGuard + " Moving a form's content onto one page must leave the form itself, and the other pages that draw it, alone.",
            () => FormPdf.Build([FormPdf.PrintedPage, FormPdf.PrintedPage], FormPdf.PrintedForm),
            [Replace("Hello World", "Hello PaperKnife")]),

        new(
            "forms-edit-own-resources",
            "Editing text in a form XObject whose font /F1 is Helvetica-Bold, on a page whose /F1 is Helvetica, keeps each text in its own font: the form's is renamed /F1_1.",
            FormsGuard + " The form's resources must join the page's under new names where the page uses the same names for others.",
            () => FormPdf.SinglePage(FormTextTests.PageTextThenForm, FormTextTests.FormWithItsOwnF1),
            [Replace("Hello World", "Hello PaperKnife")]),

        new(
            "forms-edit-states-left-saved",
            "Editing text in a form XObject that leaves two graphics states saved, with its scaling and color, applies, and the line the page draws after the form stays as it was.",
            FormsGuard + " A form's content must end where the form ended, with every graphics state it left saved restored, as PDFium does.",
            () => FormPdf.SinglePage("/Fm1 Do BT /F1 12 Tf 72 100 Td (After the form) Tj ET\n", FormTextTests.FormLeavingStatesSaved),
            [Replace("Hello World", "Hello PaperKnife")]),

        new(
            "forms-edit-pdfium-rewrite",
            "The edit of forms-edit-printed-page through PDFium's page rewrite applies, and undo restores the file.",
            FormsGuard + " Moving a form's content onto the page must work for both ways of editing.",
            () => FormPdf.SinglePage(FormPdf.PrintedPage, new FormXObject(RawPdf.BaseContent)),
            [Replace("Hello World", "Hello PaperKnife", contentEditing: false), Undo()]),

        new(
            "forms-edit-undo-redo-renumbers",
            "Editing the second line of forms-edit-printed-page, then undo and redo: the line's first object is 2 inside the form and 1 on the page, so object indexes don't identify it across the history.",
            "Apps kept the selection across undo and redo by object index, which after undoing an edit of text in a form named another line, so the next edit would have changed it (found in review before v0.6.0). They keep it by position (FindTextRun).",
            () => FormPdf.SinglePage(FormPdf.PrintedPage, FormPdf.PrintedForm),
            [Replace("This line must not move", "This line moved"), Undo(), Redo()]),

        new(
            "forms-page-text-leaves-forms-alone",
            "Editing the page's own text on a page that also draws a form XObject leaves the form as it is.",
            "Edits of the page's own text must not take its form XObjects apart (v0.6.0).",
            () => FormPdf.SinglePage(FormTextTests.PageTextThenForm, FormPdf.PrintedForm),
            [Replace("Page text", "Page text, edited")]),

        RefusedForm(
            "forms-refused-transparency-group",
            "a transparency group, which is drawn as a whole",
            new FormXObject(RawPdf.BaseContent, "/Group << /S /Transparency >>")),

        RefusedForm(
            "forms-refused-optional-content",
            "optional content (a layer), which can be hidden",
            new FormXObject(RawPdf.BaseContent, "/OC << /Type /OCG /Name (Layer) >>")),

        RefusedForm(
            "forms-refused-structure",
            "accessibility tags (/StructParents), which would lose their place in the structure tree",
            new FormXObject(RawPdf.BaseContent, "/StructParents 0")),

        RefusedForm(
            "forms-refused-state-not-saved",
            "content that restores a graphics state it didn't save, which on the page would restore one of the page's",
            new FormXObject("Q " + RawPdf.BaseContent)),

        RefusedForm(
            "forms-refused-marked-content-left-open",
            "content that leaves marked content open, which on the page would take in the page's content after it",
            new FormXObject("/Span BMC " + RawPdf.BaseContent)),

        new(
            "forms-refused-encrypted",
            "Editing text in a form XObject of an encrypted PDF is refused, and the document is left as it was.",
            "PaperKnife can't yet write the content of a form XObject onto a page of an encrypted PDF; it must refuse rather than write it unencrypted (v0.6.0).",
            () => EncryptedPdf.SinglePage("/Fm1 Do\n", AllPermissions, revision: 3, form: RawPdf.BaseContent),
            [Replace("Hello World", "Hello PaperKnife")]),
    ];

    /// <summary>A case whose form XObject PaperKnife must refuse to move onto the page, leaving the document as it was.</summary>
    private static CorpusCase RefusedForm(string id, string what, FormXObject form) => new(
        id,
        $"Editing text in a form XObject with {what}, is refused, and the document is left as it was.",
        "Moving such a form's content onto the page would change the page; PaperKnife must refuse to edit its text (v0.6.0).",
        () => FormPdf.SinglePage(FormPdf.PrintedPage, form),
        [Replace("Hello World", "Hello PaperKnife")]);
}

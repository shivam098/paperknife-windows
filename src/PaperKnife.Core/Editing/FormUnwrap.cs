using System.Globalization;
using System.Text;
using PaperKnife.Core.Content;
using PaperKnife.Core.Syntax;
using static PaperKnife.Core.Pdfium.PdfiumNative;

namespace PaperKnife.Core.Editing;

/// <summary>A page with the content of one of its form XObjects moved onto it, or why that can't be done.</summary>
internal sealed record FormUnwrapResult(byte[]? Candidate, string? Problem);

/// <summary>
/// Moves the content of a form XObject a page draws onto the page itself, so that the text in it
/// can be edited like the page's own text (see <see cref="DocumentSession"/>). Some programs put a
/// whole page into one form XObject, for example when they print a PDF to a new PDF. The operation
/// that draws the form becomes the form's content, drawn as PDFium draws the form: in the form's
/// matrix, clipped to its bounding box, in a graphics state of its own. The form's resources join
/// the page's, renamed where the page already uses a name for something else. The page gets a
/// content stream and resources of its own, appended as an incremental update, so other pages and
/// the form itself stay as they were. The result must then look and read exactly as before.
/// </summary>
internal static class FormUnwrap
{
    public const string UnreadableMessage =
        "PaperKnife can't read the block of content this text is part of (a form XObject) with certainty, so it can't edit this text.";

    public const string UnsupportedMessage =
        "This text is part of a block of content (a form XObject) that PaperKnife can't take apart yet, because it uses transparency, layers, accessibility tags or content from another file, so it can't edit this text.";

    public const string EncryptedMessage =
        "This text is part of a block of content (a form XObject), which PaperKnife can't take apart in encrypted PDFs yet, so it can't edit this text.";

    public const string NoRoomMessage =
        "This text is part of a block of content (a form XObject) that PaperKnife would have to take apart, and the PDF has too many objects for that.";

    public const string ChangedMessage =
        "PaperKnife couldn't take apart the block of content this text is part of (a form XObject) without changing the page, so it can't edit this text.";

    /// <summary>A detail of an applied edit of text that was in a form XObject.</summary>
    public const string MovedDetail =
        "This text was part of a block of content (a form XObject), so PaperKnife first moved that block onto the page itself, checking that the page still looked and read exactly the same.";

    // The kinds of resources content refers to by name (ISO 32000-1, 7.8.3).
    private static readonly string[] Categories = ["ExtGState", "ColorSpace", "Pattern", "Shading", "XObject", "Font", "Properties"];

    /// <param name="objectTypes">The types of the objects the page draws itself, as PDFium reads them.</param>
    /// <param name="formIndex">The form XObject's index among them.</param>
    public static FormUnwrapResult Unwrap(PdfFile file, PdfPageNode page, IReadOnlyList<int> objectTypes, int formIndex)
    {
        if (file.Size > PdfFile.MaxObjectNumber)
        {
            return Problem(NoRoomMessage);
        }

        if (file.GetContentStreams(page.Dict) is not { } streams)
        {
            return Problem(UnreadableMessage);
        }

        // PDFium joins a page's content streams with one space.
        var joined = new MemoryStream();
        foreach (var reference in streams)
        {
            if (file.GetObject(reference.Number) is not CosStream stream || file.DecodeStream(stream, out _) is not { } data
                || joined.Length + data.Length > StreamFilters.MaxDecodedLength)
            {
                return Problem(UnreadableMessage);
            }

            joined.Write(data);
            joined.WriteByte((byte)' ');
        }

        var content = joined.ToArray();
        if (ContentParser.Parse(content) is not { } ops)
        {
            return Problem(UnreadableMessage);
        }

        // PDFium makes a form object of every operation that draws a form XObject, in order.
        var xobjects = file.ResolveDict(page.Resources?["XObject"]);
        var draws = new List<(ContentOp Op, CosStream Form)>();
        foreach (var op in ops)
        {
            if (op.Operator == "Do" && op.Operands is [CosName name] && file.Resolve(xobjects?[name.Value]) is CosStream xobject
                && file.ResolveName(xobject.Dict["Subtype"]) == "Form")
            {
                draws.Add((op, xobject));
            }
        }

        if (formIndex < 0 || formIndex >= objectTypes.Count || objectTypes[formIndex] != FPDF_PAGEOBJ_FORM
            || draws.Count != objectTypes.Count(t => t == FPDF_PAGEOBJ_FORM))
        {
            return Problem(UnreadableMessage);
        }

        // A transparency group is drawn as a whole, optional content can be hidden, and a form that
        // is in the structure tree or refers to another file is a unit; on the page, none of it would be.
        var (draw, form) = draws[objectTypes.Take(formIndex).Count(t => t == FPDF_PAGEOBJ_FORM)];
        var dict = form.Dict;
        if (dict["Group"] is not null || dict["OC"] is not null || dict["Ref"] is not null
            || dict["StructParents"] is not null || dict["StructParent"] is not null)
        {
            return Problem(UnsupportedMessage);
        }

        var box = Numbers(file, dict["BBox"], 4);
        var matrix = dict["Matrix"] is null ? [] : Numbers(file, dict["Matrix"], 6);
        if (box is null || matrix is null || file.DecodeStream(form, out _) is not { } formContent
            || ContentParser.Parse(formContent) is not { } formOps || OpenStates(formOps) is not { } open)
        {
            return Problem(UnreadableMessage);
        }

        var (resources, renames) = MergeResources(file, page.Resources, dict["Resources"] is { } own ? file.ResolveDict(own) : null);
        if (renames.Count > 0)
        {
            if (Rename(formContent, formOps, renames) is not { } renamed)
            {
                return Problem(UnreadableMessage);
            }

            formContent = renamed;
        }

        // Line breaks around the form's content keep its first and last tokens apart from the page's.
        var before = new StringBuilder("\nq ");
        if (matrix.Length > 0)
        {
            before.Append(string.Join(' ', matrix.Select(n => n.Raw))).Append(" cm ");
        }

        var (x0, y0, x1, y1) = (box[0].Raw, box[1].Raw, box[2].Raw, box[3].Raw);
        before.Append(CultureInfo.InvariantCulture, $"{x0} {y0} m {x1} {y0} l {x1} {y1} l {x0} {y1} l h W n\n");
        var after = new StringBuilder("\n");
        for (var i = 0; i < open; i++)
        {
            after.Append("Q\n");
        }

        after.Append("Q\n");
        var output = new MemoryStream();
        output.Write(content, 0, draw.Start);
        Write(output, before.ToString());
        output.Write(formContent);
        Write(output, after.ToString());
        output.Write(content, draw.End, content.Length - draw.End);

        var number = file.Size;
        var pageEntries = new Dictionary<string, CosObject>(page.Dict.Entries, StringComparer.Ordinal)
        {
            ["Contents"] = new CosRef(number, 0),
            ["Resources"] = new CosDict(resources),
        };
        var candidate = IncrementalUpdate.Append(
            file,
            [new StreamUpdate(number, 0, output.ToArray()), new ValueUpdate(page.Number, page.Generation, new CosDict(pageEntries))]);
        return new FormUnwrapResult(candidate, null);
    }

    /// <summary>
    /// How many graphics states the content leaves saved, which PDFium restores when the form ends;
    /// null when it restores one it didn't save, or ends marked content it didn't begin, or leaves
    /// a text object or marked content open: on the page, that would reach into the page's own content.
    /// </summary>
    private static int? OpenStates(IReadOnlyList<ContentOp> ops)
    {
        var depth = 0;
        var marks = 0;
        var inText = false;
        foreach (var op in ops)
        {
            switch (op.Operator)
            {
                case "q":
                    depth++;
                    break;
                case "Q":
                    if (depth == 0)
                    {
                        return null;
                    }

                    depth--;
                    break;
                case "BMC" or "BDC":
                    marks++;
                    break;
                case "EMC":
                    if (marks == 0)
                    {
                        return null;
                    }

                    marks--;
                    break;
                case "BT":
                    if (inText)
                    {
                        return null;
                    }

                    inText = true;
                    break;
                case "ET":
                    if (!inText)
                    {
                        return null;
                    }

                    inText = false;
                    break;
            }
        }

        return inText || marks != 0 ? null : depth;
    }

    /// <summary>
    /// The page's resources with the form's added: where the page uses one of the form's names for
    /// something else, the form's resource gets a new name, which <paramref name="renames"/> gives.
    /// A form without resources of its own uses the page's.
    /// </summary>
    private static (Dictionary<string, CosObject> Resources, Dictionary<(string Category, string Name), string> Renames) MergeResources(
        PdfFile file, CosDict? pageResources, CosDict? formResources)
    {
        var resources = new Dictionary<string, CosObject>(pageResources?.Entries ?? [], StringComparer.Ordinal);
        var renames = new Dictionary<(string Category, string Name), string>();
        if (formResources is null)
        {
            return (resources, renames);
        }

        foreach (var category in Categories)
        {
            if (file.ResolveDict(formResources[category]) is not { } formNames)
            {
                continue;
            }

            var names = new Dictionary<string, CosObject>(file.ResolveDict(pageResources?[category])?.Entries ?? [], StringComparer.Ordinal);
            foreach (var (name, value) in formNames.Entries)
            {
                if (!names.TryGetValue(name, out var existing))
                {
                    names[name] = value;
                }
                else if (!SameObject(existing, value))
                {
                    var n = 1;
                    string newName;
                    do
                    {
                        newName = string.Create(CultureInfo.InvariantCulture, $"{name}_{n++}");
                    }
                    while (names.ContainsKey(newName) || formNames[newName] is not null);

                    names[newName] = value;
                    renames[(category, name)] = newName;
                }
            }

            resources[category] = new CosDict(names);
        }

        if (!resources.ContainsKey("ProcSet") && formResources["ProcSet"] is { } procSet)
        {
            resources["ProcSet"] = procSet;
        }

        return (resources, renames);
    }

    private static bool SameObject(CosObject a, CosObject b) => (a, b) switch
    {
        (CosRef x, CosRef y) => x.Number == y.Number && x.Generation == y.Generation,
        (CosRef, _) or (_, CosRef) => false,
        _ => CosWriter.ToText(a) == CosWriter.ToText(b),
    };

    /// <summary>
    /// The content with the renamed resources' new names; null when an inline image might name a
    /// renamed color space, as PaperKnife doesn't rewrite inline images.
    /// </summary>
    private static byte[]? Rename(byte[] content, IReadOnlyList<ContentOp> ops, Dictionary<(string Category, string Name), string> renames)
    {
        var colorSpaces = renames.Keys.Any(k => k.Category == "ColorSpace");
        var output = new MemoryStream();
        var position = 0;
        foreach (var op in ops)
        {
            if (op.Operator == "BI" && colorSpaces)
            {
                return null;
            }

            CosObject[]? operands = null;
            foreach (var (index, category) in ResourceOperands(op))
            {
                if (index >= 0 && index < op.Operands.Length && op.Operands[index] is CosName name
                    && renames.TryGetValue((category, name.Value), out var newName))
                {
                    operands ??= [.. op.Operands];
                    operands[index] = new CosName(newName);
                }
            }

            if (operands is null)
            {
                continue;
            }

            var text = new StringBuilder();
            foreach (var operand in operands)
            {
                CosWriter.Write(text, operand);
                text.Append(' ');
            }

            text.Append(op.Operator);
            output.Write(content, position, op.Start - position);
            Write(output, text.ToString());
            position = op.End;
        }

        output.Write(content, position, content.Length - position);
        return output.ToArray();
    }

    /// <summary>The operands of an operation that name a resource, and the kind of resource each names.</summary>
    private static (int Index, string Category)[] ResourceOperands(ContentOp op) => op.Operator switch
    {
        "Tf" => [(0, "Font")],
        "Do" => [(0, "XObject")],
        "gs" => [(0, "ExtGState")],
        "CS" or "cs" => [(0, "ColorSpace")],
        "SCN" or "scn" => [(op.Operands.Length - 1, "Pattern")],
        "sh" => [(0, "Shading")],
        "BDC" or "DP" => [(1, "Properties")],
        _ => [],
    };

    /// <summary>The numbers of an array of exactly <paramref name="count"/> numbers, or null.</summary>
    private static CosNumber[]? Numbers(PdfFile file, CosObject? value, int count)
    {
        if (file.ResolveArray(value) is not { } array || array.Count != count)
        {
            return null;
        }

        var numbers = new CosNumber[count];
        for (var i = 0; i < count; i++)
        {
            if (file.Resolve(array[i]) is not CosNumber number)
            {
                return null;
            }

            numbers[i] = number;
        }

        return numbers;
    }

    private static void Write(MemoryStream output, string text) => output.Write(Encoding.Latin1.GetBytes(text));

    private static FormUnwrapResult Problem(string message) => new(null, message);
}

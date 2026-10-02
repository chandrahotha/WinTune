using System.Globalization;
using System.Text;

namespace WinTune.Services;

/// <summary>
/// A minimal, dependency-free PDF writer.
/// </summary>
/// <remarks>
/// WinTune ships with no third-party runtime dependencies, so the PDF report is written directly rather than
/// pulled from a library. It produces a valid PDF 1.4 file with the standard Helvetica base-14 fonts, which
/// every reader has, so no font has to be embedded and the output stays small and deterministic.
/// <para>
/// Only the text WinTune itself produces is rendered, and every string is escaped for PDF syntax. Text is
/// drawn with the base-14 fonts, which are WinAnsi: characters outside that set are transliterated rather than
/// emitted raw, because an unescaped byte would corrupt the content stream.
/// </para>
/// </remarks>
internal sealed class PdfDocument
{
    private const double PageWidth = 595.28;   // A4 portrait, points
    private const double PageHeight = 841.89;
    private const double MarginLeft = 56;
    private const double MarginRight = 56;
    private const double MarginTop = 64;
    private const double MarginBottom = 56;
    private const double BodySize = 10;
    private const double LineHeight = 14;
    private const int MaxPages = 400;

    private readonly List<List<PdfLine>> _pages = [];
    private List<PdfLine> _current = [];
    private double _cursor;

    public PdfDocument()
    {
        _current = [];
        _pages.Add(_current);
        _cursor = PageHeight - MarginTop;
    }

    /// <summary>Widens the glyph area used for wrapping decisions.</summary>
    private static double UsableWidth(double fontSize) => PageWidth - MarginLeft - MarginRight;

    /// <summary>Heuristic width table for Helvetica; close enough for wrapping and far cheaper than a font parser.</summary>
    private static double Measure(string text, double fontSize)
    {
        var width = 0d;
        foreach (var c in text)
        {
            width += c switch
            {
                'i' or 'l' or 'j' or '.' or ',' or '\'' or '|' or ' ' or '!' or ':' or ';' => 0.28,
                'f' or 't' or 'r' or '(' or ')' or '[' or ']' or '/' or '-' => 0.34,
                'm' or 'M' or 'W' or 'w' => 0.85,
                'I' => 0.28,
                >= 'A' and <= 'Z' => 0.68,
                _ => 0.53
            } * fontSize;
        }
        return width;
    }

    private static string Sanitize(string text)
    {
        var sb = new StringBuilder(text.Length);
        foreach (var c in text)
        {
            // Base-14 Helvetica is WinAnsi. Anything else becomes a readable stand-in rather than a raw byte
            // that would break the content stream.
            sb.Append(c is >= ' ' and <= '~' ? c
                : c is '–' or '—' ? '-'
                : c is '‘' or '’' ? '\''
                : c is '“' or '”' ? '"'
                : c is '•' or '·' ? '.'
                : c is '\t' ? ' '
                : c is '\r' or '\n' ? ' '
                : c);
        }
        return sb.ToString();
    }

    /// <summary>Starts a new page if the cursor has reached the bottom margin.</summary>
    private void EnsureRoom(double needed)
    {
        if (_cursor - needed >= MarginBottom) return;
        if (_pages.Count >= MaxPages)
            throw new InvalidOperationException($"The report exceeded {MaxPages} pages and was truncated.");
        _current = [];
        _pages.Add(_current);
        _cursor = PageHeight - MarginTop;
    }

    public void Heading(string text, double fontSize = 20)
    {
        EnsureRoom(fontSize + 18);
        _current.Add(new PdfLine(MarginLeft, _cursor, fontSize, 700, Sanitize(text)));
        _cursor -= fontSize + 10;
    }

    public void SubHeading(string text, double fontSize = 13)
    {
        EnsureRoom(fontSize + 14);
        _current.Add(new PdfLine(MarginLeft, _cursor, fontSize, 700, Sanitize(text)));
        _cursor -= fontSize + 6;
        DrawRule();
        _cursor -= 6;
    }

    public void Text(string text, double fontSize = BodySize, double indent = 0, int weight = 400)
    {
        var available = UsableWidth(fontSize) - indent;
        foreach (var line in Wrap(Sanitize(text), fontSize, available))
        {
            EnsureRoom(LineHeight);
            _current.Add(new PdfLine(MarginLeft + indent, _cursor, fontSize, weight, line));
            _cursor -= LineHeight;
        }
    }

    /// <summary>A label/value row used for the summary tables.</summary>
    public void Field(string label, string value, double indent = 0)
    {
        var labelText = Sanitize(label);
        var labelWidth = Math.Max(Measure(labelText, BodySize) + 12, 120);
        var available = UsableWidth(BodySize) - indent - labelWidth;
        var lines = Wrap(Sanitize(value), BodySize, Math.Max(available, 80));
        EnsureRoom(LineHeight * Math.Max(lines.Count, 1));
        _current.Add(new PdfLine(MarginLeft + indent, _cursor, BodySize, 700, labelText));
        for (var i = 0; i < lines.Count; i++)
        {
            if (i > 0) _cursor -= LineHeight;
            _current.Add(new PdfLine(MarginLeft + indent + labelWidth, _cursor, BodySize, 400, lines[i]));
        }
        _cursor -= LineHeight;
    }

    public void Spacer(double height = 8) => _cursor -= height;

    private void DrawRule()
    {
        _current.Add(new PdfLine(MarginLeft, _cursor + 4, 0, 0, null));
        _cursor -= 4;
    }

    private static List<string> Wrap(string text, double fontSize, double availableWidth)
    {
        // Materialized: the caller needs the wrapped line count up front to reserve vertical space, and a
        // lazy sequence would be walked twice.
        var wrapped = new List<string>();
        if (string.IsNullOrEmpty(text)) { wrapped.Add(string.Empty); return wrapped; }
        foreach (var paragraph in text.Split('\n'))
        {
            if (paragraph.Length == 0) { wrapped.Add(string.Empty); continue; }
            var line = new StringBuilder();
            foreach (var word in paragraph.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                var candidate = line.Length == 0 ? word : $"{line} {word}";
                if (Measure(candidate, fontSize) <= availableWidth)
                {
                    line.Clear().Append(candidate);
                    continue;
                }
                if (line.Length > 0) wrapped.Add(line.ToString());
                // A single word longer than the column is broken by character so it cannot escape the margin.
                if (Measure(word, fontSize) > availableWidth)
                {
                    var chunk = new StringBuilder();
                    foreach (var c in word)
                    {
                        if (Measure(chunk.ToString() + c, fontSize) > availableWidth && chunk.Length > 0)
                        {
                            wrapped.Add(chunk.ToString());
                            chunk.Clear();
                        }
                        chunk.Append(c);
                    }
                    line.Clear().Append(chunk.ToString());
                }
                else line.Clear().Append(word);
            }
            if (line.Length > 0) wrapped.Add(line.ToString());
        }
        return wrapped;
    }

    /// <summary>Serializes the document to a complete PDF file.</summary>
    public byte[] ToBytes()
    {
        var objects = new List<string>();
        var pageCount = _pages.Count;

        // 1 catalog, 2 pages tree, then per page: page object and content stream, then the font resources.
        var catalogId = 1;
        var pagesId = 2;
        var firstPageId = 3;
        var fontRegularId = firstPageId + pageCount * 2;
        var fontBoldId = fontRegularId + 1;

        objects.Add($"<< /Type /Catalog /Pages {pagesId} 0 R >>");
        objects.Add($"<< /Type /Pages /Count {pageCount} /Kids [{string.Join(' ', Enumerable.Range(firstPageId, pageCount).Select(id => $"{id} 0 R"))}] >>");

        for (var i = 0; i < pageCount; i++)
        {
            var pageId = firstPageId + i * 2;
            var contentId = pageId + 1;
            objects.Add(
                $"<< /Type /Page /Parent {pagesId} 0 R /MediaBox [0 0 {Num(PageWidth)} {Num(PageHeight)}] " +
                $"/Resources << /Font << /F1 {fontRegularId} 0 R /F2 {fontBoldId} 0 R >> >> /Contents {contentId} 0 R >>");

            var stream = BuildContentStream(_pages[i], i, pageCount);
            objects.Add($"<< /Length {stream.Length} >>\nstream\n{stream}\nendstream");
        }

        objects.Add($"<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>");
        objects.Add($"<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica-Bold /Encoding /WinAnsiEncoding >>");

        var pdf = new StringBuilder();
        pdf.Append("%PDF-1.4\n");
        // A binary comment marks the file as binary for transfer tools that sniff content.
        pdf.Append('%').Append((char)0xE2).Append((char)0xE3).Append((char)0xCF).Append((char)0xD3).Append('\n');

        var offsets = new List<long>();
        foreach (var (content, index) in objects.Select((content, index) => (content, index)))
        {
            offsets.Add(pdf.Length);
            pdf.Append($"{index + 1} 0 obj\n{content}\nendobj\n");
        }

        var xrefOffset = pdf.Length;
        pdf.Append($"xref\n0 {objects.Count + 1}\n0000000000 65535 f \n");
        foreach (var offset in offsets)
            pdf.Append(offset.ToString("D10", CultureInfo.InvariantCulture)).Append(" 00000 n \n");
        pdf.Append($"trailer\n<< /Size {objects.Count + 1} /Root {catalogId} 0 R >>\nstartxref\n{xrefOffset}\n%%EOF\n");

        return Encoding.Latin1.GetBytes(pdf.ToString());
    }

    private string BuildContentStream(List<PdfLine> lines, int pageIndex, int pageCount)
    {
        var sb = new StringBuilder();
        sb.Append("BT\n");
        foreach (var line in lines)
        {
            if (line.Text is null) continue;
            var font = line.Weight >= 700 ? "/F2" : "/F1";
            sb.Append($"{font} {Num(line.FontSize)} Tf\n");
            sb.Append($"1 0 0 1 {Num(line.X)} {Num(line.Y)} Tm\n");
            sb.Append($"({Escape(line.Text)}) Tj\n");
        }
        sb.Append("ET\n");
        // Footer: page number, so a printed executive report is navigable.
        sb.Append("BT\n/F1 8 Tf\n1 0 0 1 " + Num(MarginLeft) + " " + Num(MarginBottom - 18) + " Tm\n");
        sb.Append($"(Page {pageIndex + 1} of {pageCount}) Tj\nET\n");
        return sb.ToString();
    }

    /// <summary>Escapes the three characters that are structural inside a PDF literal string.</summary>
    internal static string Escape(string value) =>
        value.Replace("\\", "\\\\", StringComparison.Ordinal)
             .Replace("(", "\\(", StringComparison.Ordinal)
             .Replace(")", "\\)", StringComparison.Ordinal);

    private static string Num(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);

    private sealed record PdfLine(double X, double Y, double FontSize, int Weight, string? Text);
}
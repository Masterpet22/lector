using System.Net;
using System.Text;
using NebulaReader.Models;

namespace NebulaReader.Services;

public static class PdfAdaptiveHtmlBuilder
{
    public static string Build(PdfTextPage page, BookReaderPreferences preferences)
    {
        var output = new StringBuilder("<!doctype html><html><head><meta name='viewport' content='width=device-width,initial-scale=1,maximum-scale=5'>");
        output.Append("<meta http-equiv='Content-Security-Policy' content=\"default-src 'none'; img-src data:; style-src 'unsafe-inline'; script-src 'none'; connect-src 'none'\">");
        output.Append("<style>html{background:#fff;}body{max-width:50rem;margin:auto;padding:1.2rem 1.4rem 4rem;line-height:1.65;overflow-wrap:break-word;}p{margin:0 0 1em;white-space:pre-line;}img{max-width:100%;height:auto;display:block;margin:1em auto;}");
        output.Append("body.image-only{max-width:none;padding:.5rem .5rem 4rem;}body.image-only img{width:100%;margin:0 auto 1rem;}");
        output.Append("</style><style id='nebula-reader-style'>");
        output.Append(ReadingTextStyle.BuildCss(preferences));
        output.Append(page.HasText ? "</style></head><body>" : "</style></head><body class='image-only'>");
        var images = page.Images.OrderByDescending(image => image.Top).ThenBy(image => image.Left)
            .Select(image => (Image: image, After: FindInsertionIndex(page.Text, image))).ToArray();
        for (var i = -1; i < page.Text.Count; i++)
        {
            if (i >= 0)
            {
                output.Append("<p data-block='").Append(i).Append("'>");
                output.Append(WebUtility.HtmlEncode(page.Text[i].Text));
                output.Append("</p>");
            }
            foreach (var image in images.Where(item => item.After == i))
            {
                output.Append("<img alt='Ilustración de la página' src='data:");
                output.Append(image.Image.MimeType).Append(";base64,");
                output.Append(Convert.ToBase64String(image.Image.Data)).Append("'>");
            }
        }
        output.Append("</body></html>");
        return output.ToString();
    }

    internal static int FindInsertionIndex(IReadOnlyList<PdfTextElement> blocks, PdfImageElement image)
    {
        if (blocks.Count == 0) return -1;
        // A cover retained alongside a few OCR lines should precede its transcript.
        if (blocks.Count <= 8 && blocks.Sum(block => block.Text.Count(char.IsLetterOrDigit)) < 100 &&
            image.Left <= 1 && image.Bottom <= 1 &&
            image.Right > blocks.Max(block => block.Right) &&
            image.Top > blocks.Max(block => block.Top)) return -1;
        var matching = Enumerable.Range(0, blocks.Count).Where(i =>
            Math.Min(blocks[i].Right, image.Right) - Math.Max(blocks[i].Left, image.Left) > 0).ToArray();
        if (matching.Length == 0) matching = Enumerable.Range(0, blocks.Count).ToArray();
        var preceding = -1;
        var following = blocks.Count;
        var aboveDistance = double.MaxValue;
        var belowDistance = double.MaxValue;
        foreach (var i in matching)
        {
            var block = blocks[i];
            var above = block.Bottom - image.Top;
            if (above >= -2 && above < aboveDistance)
            {
                aboveDistance = above;
                preceding = i;
            }
            var below = image.Bottom - block.Top;
            if (below >= -2 && below < belowDistance)
            {
                belowDistance = below;
                following = i;
            }
        }
        if (preceding >= 0 && (following == blocks.Count || preceding < following)) return preceding;
        if (following < blocks.Count) return following - 1;

        // An illustration may sit beside a paragraph. Keep the paragraph intact and
        // insert beside its closest block in the established column reading order.
        var closest = double.MaxValue;
        var selected = -1;
        foreach (var i in matching)
        {
            var block = blocks[i];
            var distance = Math.Abs((block.Top + block.Bottom) - (image.Top + image.Bottom));
            if (distance >= closest) continue;
            closest = distance;
            selected = (block.Top + block.Bottom) / 2 >= (image.Top + image.Bottom) / 2 ? i : i - 1;
        }
        return selected;
    }
}

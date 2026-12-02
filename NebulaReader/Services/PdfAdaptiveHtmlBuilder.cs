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
        output.Append("<style>html{background:#fff;}body{max-width:50rem;margin:auto;padding:1.2rem 1.4rem 4rem;line-height:1.65;overflow-wrap:break-word;}p{margin:0 0 1em;}img{max-width:100%;height:auto;display:block;margin:1em auto;}");
        output.Append("</style><style id='nebula-reader-style'>");
        output.Append(ReadingTextStyle.BuildCss(preferences));
        output.Append("</style></head><body>");
        var images = page.Images.Select(image => (Image: image, After: FindPrecedingBlock(page.Text, image))).ToArray();
        for (var i = -1; i < page.Text.Count; i++)
        {
            if (i >= 0)
            {
                output.Append("<p data-block='").Append(i).Append("'>");
                output.Append(WebUtility.HtmlEncode(page.Text[i].Text).Replace("\n", "<br>"));
                output.Append("</p>");
            }
            foreach (var image in images.Where(item => item.After == i))
            {
                output.Append("<img alt='Ilustración de la página' src='data:image/png;base64,");
                output.Append(Convert.ToBase64String(image.Image.Png)).Append("'>");
            }
        }
        output.Append("</body></html>");
        return output.ToString();
    }

    private static int FindPrecedingBlock(IReadOnlyList<PdfTextElement> blocks, PdfImageElement image)
    {
        var selected = -1;
        var closest = double.MaxValue;
        for (var i = 0; i < blocks.Count; i++)
        {
            var block = blocks[i];
            var horizontalOverlap = Math.Min(block.Right, image.Right) - Math.Max(block.Left, image.Left);
            if (horizontalOverlap <= 0 || block.Bottom < image.Top) continue;
            var distance = block.Bottom - image.Top;
            if (distance >= closest) continue;
            closest = distance;
            selected = i;
        }
        return selected;
    }
}

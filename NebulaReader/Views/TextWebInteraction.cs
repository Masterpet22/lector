using Microsoft.Maui.ApplicationModel.DataTransfer;
using Microsoft.Maui.Dispatching;
using System.Text.Json;

namespace NebulaReader.Views;

/// <summary>Uses WebView's native text selection so handles, mouse, keyboard and scroll stay aligned.</summary>
internal static class TextWebInteraction
{
    public sealed record SelectionAnchor(int Start, int Length, string Quote, string AnchorText,
        string Prefix, string Suffix);

    public static async Task<SelectionAnchor?> ReadSelectionAnchorAsync(WebView web)
    {
        const string script = "(() => {const s=window.getSelection();if(!s||s.isCollapsed||!s.rangeCount)return '';" +
            "const r=s.getRangeAt(0);if(r.startContainer.nodeType!==3||r.endContainer.nodeType!==3)return '';" +
            "let start=-1,end=-1,sum=0;const w=document.createTreeWalker(document.body,NodeFilter.SHOW_TEXT);" +
            "while(w.nextNode()){const n=w.currentNode;if(n===r.startContainer)start=sum+r.startOffset;" +
            "if(n===r.endContainer)end=sum+r.endOffset;sum+=n.length;}" +
            "if(start<0||end<=start)return '';const full=document.body.textContent||'';" +
            "return encodeURIComponent(JSON.stringify({Start:start,Length:end-start,Quote:s.toString()," +
            "AnchorText:full.slice(start,end),Prefix:full.slice(Math.max(0,start-48),start)," +
            "Suffix:full.slice(end,end+48)}));})()";
        try
        {
            var encoded = (await web.EvaluateJavaScriptAsync(script))?.Trim('"', ' ');
            if (string.IsNullOrEmpty(encoded)) return null;
            var anchor = JsonSerializer.Deserialize<SelectionAnchor>(Uri.UnescapeDataString(encoded));
            return anchor is { Length: > 0 } && !string.IsNullOrWhiteSpace(anchor.Quote) ? anchor : null;
        }
        catch { return null; }
    }
    public static async Task<string> ReadSelectionAsync(WebView web)
    {
        try
        {
            var encoded = (await web.EvaluateJavaScriptAsync(
                "encodeURIComponent(window.getSelection()?.toString()||'')"))?.Trim('"', ' ');
            return encoded == null ? "" : Uri.UnescapeDataString(encoded);
        }
        catch { return ""; }
    }

    public static async Task ClearSelectionAsync(WebView web)
    {
        try { await web.EvaluateJavaScriptAsync("window.getSelection()?.removeAllRanges();true"); }
        catch { }
    }

    public static async Task HighlightAsync(WebView web, int offset, int length)
    {
        var script = $"(() => {{const start={Math.Max(0, offset)},end={Math.Max(0, offset + length)};" +
            "const walk=document.createTreeWalker(document.body,NodeFilter.SHOW_TEXT);let node,sum=0,first=null,last=null;" +
            "while((node=walk.nextNode())){const next=sum+node.length;" +
            "if(first===null&&start<next)first=[node,start-sum];" +
            "if(first!==null&&end<=next){last=[node,Math.max(0,end-sum)];break;}sum=next;}" +
            "if(!first||!last)return false;const range=document.createRange();" +
            "range.setStart(first[0],first[1]);range.setEnd(last[0],last[1]);" +
            "const selection=window.getSelection();selection.removeAllRanges();selection.addRange(range);" +
            "const rect=range.getBoundingClientRect();window.scrollTo(0,rect.top+window.scrollY-72);return true;})()";
        try { await web.EvaluateJavaScriptAsync(script); }
        catch { /* Search navigation still opens the correct chapter or page. */ }
    }
}

internal sealed class TextSelectionBar : ContentView
{
    private readonly WebView _web;
    private readonly ContentPage _owner;
    private IDispatcherTimer? _timer;
    private bool _reading;
    private int _selectionGeneration;
    private string _selection = "";

    public TextSelectionBar(WebView web, ContentPage owner, Func<TextWebInteraction.SelectionAnchor, Task> comment)
    {
        _web = web;
        _owner = owner;
        IsVisible = false;
        BackgroundColor = Color.FromArgb("#211E2A");
        var copy = new Button { Text = "Copiar" };
        copy.Clicked += async (_, _) =>
        {
            var text = await CurrentSelectionAsync();
            if (text.Length > 0) await Clipboard.Default.SetTextAsync(text);
        };
        var share = new Button { Text = "Compartir texto" };
        share.Clicked += async (_, _) =>
        {
            var text = await CurrentSelectionAsync();
            if (text.Length == 0) return;
            try { await Share.Default.RequestAsync(new ShareTextRequest { Text = text, Title = "Compartir texto" }); }
            catch
            {
                await Clipboard.Default.SetTextAsync(text);
                await _owner.DisplayAlertAsync("Texto copiado", "No hay una aplicación disponible para compartir. El fragmento se copió al portapapeles.", "Cerrar");
            }
        };
        var addComment = new Button { Text = "Comentar" };
        addComment.Clicked += async (_, _) =>
        {
            var anchor = await TextWebInteraction.ReadSelectionAnchorAsync(_web);
            if (anchor == null)
            {
                await _owner.DisplayAlertAsync("Selecciona texto", "Selecciona un fragmento de texto para comentarlo.", "Cerrar");
                return;
            }
            await comment(anchor);
        };
        var layout = new Grid { ColumnDefinitions = { new ColumnDefinition(GridLength.Auto),
            new ColumnDefinition(GridLength.Auto),
            new ColumnDefinition(GridLength.Auto) },
            HorizontalOptions = LayoutOptions.Center, Padding = new Thickness(4, 2), ColumnSpacing = 2 };
        layout.Add(copy, 0, 0); layout.Add(share, 1, 0); layout.Add(addComment, 2, 0);
        Content = new ScrollView { Orientation = ScrollOrientation.Horizontal, Content = layout };
    }

    public void Start()
    {
        _timer ??= Dispatcher.CreateTimer();
        _timer.Interval = TimeSpan.FromMilliseconds(400);
        _timer.Tick -= OnTick;
        _timer.Tick += OnTick;
        _timer.Start();
    }

    public void Stop()
    {
        _timer?.Stop();
        _selectionGeneration++;
        _selection = "";
        IsVisible = false;
    }

    public async Task ClearAsync()
    {
        _selectionGeneration++;
        await TextWebInteraction.ClearSelectionAsync(_web);
        _selection = "";
        IsVisible = false;
    }

    private async void OnTick(object? sender, EventArgs e)
    {
        if (_reading) return;
        _reading = true;
        var generation = _selectionGeneration;
        try
        {
            var text = await TextWebInteraction.ReadSelectionAsync(_web);
            if (generation != _selectionGeneration) return;
            _selection = text;
            IsVisible = !string.IsNullOrWhiteSpace(text);
        }
        finally { _reading = false; }
    }

    private async Task<string> CurrentSelectionAsync()
    {
        var current = await TextWebInteraction.ReadSelectionAsync(_web);
        return current.Length > 0 ? current : _selection;
    }
}

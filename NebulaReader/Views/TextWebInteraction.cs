using Microsoft.Maui.ApplicationModel.DataTransfer;
using Microsoft.Maui.Dispatching;
using NebulaReader.Models;
using NebulaReader.Services;
using System.Runtime.CompilerServices;
using System.Text.Json;

namespace NebulaReader.Views;

/// <summary>Uses WebView's native text selection so handles, mouse, keyboard and scroll stay aligned.</summary>
internal static class TextWebInteraction
{
    public const string ImmersiveToggleUrl = "nebula-ui://toggle-chrome";
    public const string ContinuousNeedNextUrl = "nebula-ui://continuous-next";
    public const string ContinuousNeedPrevUrl = "nebula-ui://continuous-prev";
    public const string ContinuousActivePagePrefix = "nebula-ui://continuous-page/";

    public sealed record SelectionAnchor(int Start, int Length, string Quote, string AnchorText,
        string Prefix, string Suffix, int? PageNumber = null);

    public static async Task InstallImmersiveTapHandlerAsync(WebView web)
    {
        const string script = "(() => {if(window.__nebulaImmersiveTapInstalled)return true;" +
            "window.__nebulaImmersiveTapInstalled=true;" +
            "let downX=0,downY=0,downTime=0;" +
            "document.addEventListener('pointerdown',(e)=>{downX=e.clientX;downY=e.clientY;downTime=Date.now();},{passive:true});" +
            "document.addEventListener('click',(e)=>{" +
            "if(e.defaultPrevented||e.button!==0)return;" +
            "if(Date.now()-downTime>450)return;" +
            "if(Math.hypot(e.clientX-downX,e.clientY-downY)>14)return;" +
            "const sel=window.getSelection?.();if(sel&&!sel.isCollapsed&&sel.toString().trim().length>0)return;" +
            "if(e.target&&e.target.closest&&e.target.closest('a,button,input,textarea,select,label,mark'))return;" +
            "const rx=e.clientX/Math.max(1,window.innerWidth),ry=e.clientY/Math.max(1,window.innerHeight);" +
            "if(rx>=0.15&&rx<=0.85&&ry>=0.12&&ry<=0.88){window.location.href='" + ImmersiveToggleUrl + "';}" +
            "},false);return true;})()";
        try { await web.EvaluateJavaScriptAsync(script); }
        catch { /* Document remains readable even if tap handler cannot be attached. */ }
    }

    public sealed record WebHighlightSpan(string Id, int Start, int Length, string CssBackground, bool IsComment = false);

#if ANDROID
    private static readonly ConditionalWeakTable<Android.Webkit.WebView, object> ManagedReaderWebViews = new();

    internal static bool ShouldSuppressNativeActionMode(Android.Views.View? focused)
    {
        // Nunca suprimir el menú nativo al editar texto en entradas de búsqueda, comentarios o metadatos.
        if (focused is Android.Widget.EditText) return false;
        if (focused is Android.Webkit.WebView webView && ManagedReaderWebViews.TryGetValue(webView, out _))
            return true;

        var parent = focused?.Parent;
        while (parent != null)
        {
            if (parent is Android.Webkit.WebView parentWeb && ManagedReaderWebViews.TryGetValue(parentWeb, out _))
                return true;
            parent = parent.Parent;
        }

        foreach (var pair in ManagedReaderWebViews)
        {
            if (pair.Key.IsShown && pair.Key.WindowVisibility == Android.Views.ViewStates.Visible)
                return true;
        }
        return false;
    }
#endif

    public static void SuppressNativeSelectionMenu(WebView web)
    {
        void Apply()
        {
#if ANDROID
            if (web.Handler?.PlatformView is Android.Webkit.WebView androidWeb)
                ManagedReaderWebViews.AddOrUpdate(androidWeb, new object());
#elif WINDOWS
            if (web.Handler?.PlatformView is Microsoft.UI.Xaml.Controls.WebView2 webView2)
            {
                void ConfigureCore(Microsoft.Web.WebView2.Core.CoreWebView2? core)
                {
                    if (core == null) return;
                    core.Settings.AreDefaultContextMenusEnabled = false;
                    core.ContextMenuRequested += (_, args) => args.Handled = true;
                }
                if (webView2.CoreWebView2 != null) ConfigureCore(webView2.CoreWebView2);
                else webView2.CoreWebView2Initialized += (_, _) => ConfigureCore(webView2.CoreWebView2);
            }
#endif
        }

        web.HandlerChanged += (_, _) => Apply();
        Apply();
    }

    public static async Task<SelectionAnchor?> ReadSelectionAnchorAsync(WebView web)
    {
        const string script = "(() => {const s=window.getSelection();if(!s||s.isCollapsed||!s.rangeCount)return '';" +
            "const r=s.getRangeAt(0);if(r.startContainer.nodeType!==3||r.endContainer.nodeType!==3)return '';" +
            "const sec=r.startContainer.parentElement?.closest?.('section.nebula-pdf-page[data-page]')||null;" +
            "const root=sec||document.body;const pageNum=sec?parseInt(sec.dataset.page,10):null;" +
            "let start=-1,end=-1,sum=0;const w=document.createTreeWalker(root,NodeFilter.SHOW_TEXT);" +
            "while(w.nextNode()){const n=w.currentNode;if(n===r.startContainer)start=sum+r.startOffset;" +
            "if(n===r.endContainer)end=sum+r.endOffset;sum+=n.length;}" +
            "if(start<0||end<=start)return '';const full=root.textContent||'';" +
            "return encodeURIComponent(JSON.stringify({Start:start,Length:end-start,Quote:s.toString()," +
            "AnchorText:full.slice(start,end),Prefix:full.slice(Math.max(0,start-48),start)," +
            "Suffix:full.slice(end,end+48),PageNumber:Number.isFinite(pageNum)?pageNum:null}));})()";
        try
        {
            var encoded = (await web.EvaluateJavaScriptAsync(script))?.Trim('"', ' ');
            if (string.IsNullOrEmpty(encoded)) return null;
            var anchor = JsonSerializer.Deserialize<SelectionAnchor>(Uri.UnescapeDataString(encoded));
            return anchor is { Length: > 0 } && !string.IsNullOrWhiteSpace(anchor.Quote) ? anchor : null;
        }
        catch { return null; }
    }

    public static async Task<string> ReadBodyTextAsync(WebView web, int? pageNumber = null)
    {
        try
        {
            var rootExpr = pageNumber is > 0
                ? $"document.querySelector('section.nebula-pdf-page[data-page=\"{pageNumber.Value}\"]')"
                : "document.body";
            var encoded = (await web.EvaluateJavaScriptAsync(
                $"encodeURIComponent(({rootExpr})?.textContent||'')"))?.Trim('"', ' ');
            return string.IsNullOrEmpty(encoded) ? "" : Uri.UnescapeDataString(encoded);
        }
        catch { return ""; }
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

    /// <summary>
    /// Re-renders persistent highlight and comment marks in the DOM without changing textContent offsets.
    /// When pageNumber is provided, scopes unwrapping and rendering to that continuous-mode section.
    /// </summary>
    public static async Task RenderAnnotationsAsync(WebView web, IReadOnlyList<WebHighlightSpan> spans, int? pageNumber = null)
    {
        var payload = JsonSerializer.Serialize(spans.Select(s => new
        {
            id = s.Id,
            start = Math.Max(0, s.Start),
            end = Math.Max(0, s.Start + s.Length),
            bg = s.CssBackground,
            comment = s.IsComment
        }));
        var rootExpr = pageNumber is > 0
            ? $"document.querySelector('section.nebula-pdf-page[data-page=\"{pageNumber.Value}\"]')"
            : "document.body";
        var script = $"(() => {{const root={rootExpr};if(!root)return true;const items={payload};" +
            "const unwrap=(sel)=>{root.querySelectorAll(sel).forEach(m=>{const p=m.parentNode;if(!p)return;" +
            "while(m.firstChild)p.insertBefore(m.firstChild,m);p.removeChild(m);p.normalize();});};" +
            "unwrap('mark.nebula-highlight');unwrap('mark.nebula-comment');" +
            "if(!items.length)return true;" +
            "for(const item of items){if(item.end<=item.start)continue;" +
            "const nodes=[];let sum=0;const w=document.createTreeWalker(root,NodeFilter.SHOW_TEXT);" +
            "let n;while((n=w.nextNode())){const next=sum+n.length;" +
            "if(next>item.start&&sum<item.end){const st=Math.max(0,item.start-sum);const en=Math.min(n.length,item.end-sum);" +
            "if(en>st)nodes.push([n,st,en]);}sum=next;if(sum>=item.end)break;}" +
            "for(const [node,st,en] of nodes){let target=node;if(en<target.length)target.splitText(en);" +
            "if(st>0)target=target.splitText(st);" +
            "const m=document.createElement('mark');m.className=item.comment?'nebula-comment':'nebula-highlight';" +
            "m.dataset.hlId=item.id;" +
            "m.style.cssText=item.comment?'background:rgba(170,95,230,0.18);border-bottom:2px solid rgba(168,85,247,0.85);color:inherit;border-radius:2px;'" +
            ":('background:'+item.bg+';color:inherit;border-radius:2px;');" +
            "target.parentNode.insertBefore(m,target);m.appendChild(target);}}" +
            "return true;})()";
        try { await web.EvaluateJavaScriptAsync(script); }
        catch { /* Document remains readable even if WebView is navigating away. */ }
    }

    public static async Task HighlightAsync(WebView web, int offset, int length, int? pageNumber = null)
    {
        var rootExpr = pageNumber is > 0
            ? $"document.querySelector('section.nebula-pdf-page[data-page=\"{pageNumber.Value}\"]')"
            : "document.body";
        var script = $"(() => {{const root={rootExpr};if(!root)return false;const start={Math.Max(0, offset)},end={Math.Max(0, offset + length)};" +
            "const walk=document.createTreeWalker(root,NodeFilter.SHOW_TEXT);let node,sum=0,first=null,last=null;" +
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
    private readonly Func<TextWebInteraction.SelectionAnchor, string, Task>? _onHighlight;
    private readonly Func<TextWebInteraction.SelectionAnchor, Task<TextHighlight?>>? _findHighlight;
    private readonly Func<TextHighlight, Task>? _onDeleteHighlight;
    private readonly HorizontalStackLayout _paletteRow;
    private readonly Dictionary<string, Border> _swatches = new(StringComparer.Ordinal);
    private readonly Button _removeButton;
    private IDispatcherTimer? _timer;
    private bool _reading;
    private int _selectionGeneration;
    private string _selection = "";
    private TextHighlight? _matchedHighlight;
    private string _lastColorKey = HighlightColors.DefaultKey;

    public TextSelectionBar(
        WebView web,
        ContentPage owner,
        Func<TextWebInteraction.SelectionAnchor, Task> comment,
        Func<TextWebInteraction.SelectionAnchor, string, Task>? highlight = null,
        Func<TextWebInteraction.SelectionAnchor, Task<TextHighlight?>>? findHighlight = null,
        Func<TextHighlight, Task>? deleteHighlight = null)
    {
        _web = web;
        _owner = owner;
        _onHighlight = highlight;
        _findHighlight = findHighlight;
        _onDeleteHighlight = deleteHighlight;
        IsVisible = false;
        Padding = new Thickness(10, 0, 10, 2);

        static Button CreateAction(string label, string icon, string? description = null)
        {
            var button = new Button
            {
                Text = label,
                ImageSource = icon,
                ContentLayout = new Button.ButtonContentLayout(Button.ButtonContentLayout.ImagePosition.Left, 4),
                FontSize = 11.5,
                Padding = new Thickness(7, 4),
                MinimumWidthRequest = 40,
                HeightRequest = 38,
                MinimumHeightRequest = 38,
                CornerRadius = 10,
                BackgroundColor = NebulaTheme.ControlSurface,
                BorderColor = NebulaTheme.ControlBorder,
                BorderWidth = 1,
                TextColor = Colors.White
            };
            var desc = description ?? label;
            SemanticProperties.SetDescription(button, desc);
            ToolTipProperties.SetText(button, desc);
            return button;
        }

        var copy = CreateAction("Copiar", "nebula_copy.png");
        copy.Clicked += async (_, _) =>
        {
            var text = await CurrentSelectionAsync();
            if (text.Length > 0) await Clipboard.Default.SetTextAsync(text);
            await ClearAsync();
        };
        var share = CreateAction("Compartir", "nebula_share.png", "Compartir texto");
        share.Clicked += async (_, _) =>
        {
            var text = await CurrentSelectionAsync();
            if (text.Length == 0) return;
            try
            {
                await Share.Default.RequestAsync(new ShareTextRequest { Text = text, Title = "Compartir texto" });
                await ClearAsync();
            }
            catch
            {
                await Clipboard.Default.SetTextAsync(text);
                await ClearAsync();
                await NebulaDialog.ShowAlertAsync(_owner, "Texto copiado",
                    "No hay una aplicación disponible para compartir. El fragmento se copió al portapapeles.",
                    "Cerrar", eyebrow: "COMPARTIR TEXTO", icon: "nebula_share.png");
            }
        };
        var addComment = CreateAction("Comentar", "nebula_comment.png");
        addComment.Clicked += async (_, _) =>
        {
            var anchor = await TextWebInteraction.ReadSelectionAnchorAsync(_web);
            if (anchor == null)
            {
                await NebulaDialog.ShowAlertAsync(_owner, "Selecciona texto",
                    "Selecciona un fragmento de texto para comentarlo.", "Cerrar", icon: "nebula_comment.png");
                return;
            }
            await comment(anchor);
        };

        _paletteRow = new HorizontalStackLayout
        {
            IsVisible = false,
            Spacing = 2,
            Padding = new Thickness(2, 0),
            HorizontalOptions = LayoutOptions.Center
        };
        foreach (var option in HighlightColors.Palette)
        {
            var colorOpt = option;
            var swatchVisual = new Border
            {
                WidthRequest = 28,
                HeightRequest = 28,
                HorizontalOptions = LayoutOptions.Center,
                VerticalOptions = LayoutOptions.Center,
                BackgroundColor = Color.FromArgb(colorOpt.SwatchHex),
                Stroke = NebulaTheme.ControlBorder,
                StrokeThickness = 1.5,
                StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 14 },
                InputTransparent = true
            };
            var hitButton = new Button
            {
                WidthRequest = 44,
                HeightRequest = 44,
                MinimumWidthRequest = 44,
                MinimumHeightRequest = 44,
                CornerRadius = 22
            };
            NebulaTheme.ApplyOverlayHitStyle(hitButton);
            SemanticProperties.SetDescription(hitButton, $"Resaltar en {colorOpt.Label}");
            ToolTipProperties.SetText(hitButton, $"Resaltar en {colorOpt.Label}");
            hitButton.Clicked += async (_, _) =>
            {
                var anchor = await TextWebInteraction.ReadSelectionAnchorAsync(_web);
                if (anchor == null)
                {
                    await NebulaDialog.ShowAlertAsync(_owner, "Selecciona texto",
                        "Selecciona un fragmento de texto para resaltarlo.", "Cerrar", icon: "nebula_highlight.png");
                    return;
                }
                _lastColorKey = colorOpt.Key;
                await ClearAsync();
                if (_onHighlight != null) await _onHighlight(anchor, colorOpt.Key);
            };
            var swatchHost = new Grid { WidthRequest = 44, HeightRequest = 44 };
            swatchHost.Add(swatchVisual);
            swatchHost.Add(hitButton);
            _swatches[colorOpt.Key] = swatchVisual;
            _paletteRow.Children.Add(swatchHost);
        }

        _removeButton = new Button
        {
            Text = "Quitar",
            ImageSource = "nebula_trash.png",
            ContentLayout = new Button.ButtonContentLayout(Button.ButtonContentLayout.ImagePosition.Left, 4),
            FontSize = 12,
            Padding = new Thickness(9, 2),
            MinimumWidthRequest = 40,
            HeightRequest = 32,
            MinimumHeightRequest = 32,
            CornerRadius = 10,
            BackgroundColor = NebulaTheme.DestructiveActionSurface,
            BorderColor = NebulaTheme.DestructiveActionBorder,
            BorderWidth = 1,
            TextColor = Colors.White,
            IsVisible = false
        };
        SemanticProperties.SetDescription(_removeButton, "Quitar resaltado");
        ToolTipProperties.SetText(_removeButton, "Quitar resaltado");
        _removeButton.Clicked += async (_, _) =>
        {
            var target = _matchedHighlight;
            await ClearAsync();
            if (target != null && _onDeleteHighlight != null)
                await _onDeleteHighlight(target);
        };
        _paletteRow.Children.Add(_removeButton);

        var highlightBtn = CreateAction("Resaltar", "nebula_highlight.png");
        highlightBtn.Clicked += async (_, _) =>
        {
            if (_onHighlight == null) return;
            if (!_paletteRow.IsVisible)
            {
                var anchor = await TextWebInteraction.ReadSelectionAnchorAsync(_web);
                _matchedHighlight = anchor != null && _findHighlight != null ? await _findHighlight(anchor) : null;
                SyncPaletteVisuals(_matchedHighlight?.ColorKey ?? _lastColorKey, _matchedHighlight != null);
                _paletteRow.IsVisible = true;
            }
            else
            {
                _paletteRow.IsVisible = false;
            }
        };

        var row = new HorizontalStackLayout
        {
            Spacing = 4,
            HorizontalOptions = LayoutOptions.Center,
            Children = { copy, share, addComment, highlightBtn }
        };
        var container = new VerticalStackLayout
        {
            Spacing = 4,
            Children =
            {
                new ScrollView { Orientation = ScrollOrientation.Horizontal, Content = row },
                _paletteRow
            }
        };
        Content = new Border
        {
            BackgroundColor = NebulaTheme.HudOverlay,
            Stroke = NebulaTheme.SubtleBorder,
            StrokeThickness = 1,
            StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 14 },
            Padding = new Thickness(6, 4),
            Content = container
        };
    }

    private void SyncPaletteVisuals(string activeColorKey, bool showRemove)
    {
        var normalized = HighlightColors.Normalize(activeColorKey);
        foreach (var (key, swatch) in _swatches)
        {
            var selected = string.Equals(key, normalized, StringComparison.Ordinal);
            swatch.Stroke = selected ? Colors.White : NebulaTheme.ControlBorder;
            swatch.StrokeThickness = selected ? 2.5 : 1.5;
        }
        _removeButton.IsVisible = showRemove;
    }

    public void Start()
    {
        _timer ??= Dispatcher.CreateTimer();
        _timer.Interval = TimeSpan.FromMilliseconds(350);
        _timer.Tick -= OnTick;
        _timer.Tick += OnTick;
        _timer.Start();
    }

    public void Stop()
    {
        _timer?.Stop();
        _selectionGeneration++;
        _selection = "";
        _matchedHighlight = null;
        _paletteRow.IsVisible = false;
        IsVisible = false;
    }

    public async Task ClearAsync()
    {
        _selectionGeneration++;
        await TextWebInteraction.ClearSelectionAsync(_web);
        _selection = "";
        _matchedHighlight = null;
        _paletteRow.IsVisible = false;
        IsVisible = false;
    }

    private async void OnTick(object? sender, EventArgs e)
    {
        if (_reading) return;
        _reading = true;
        var generation = _selectionGeneration;
        try
        {
            var text = (await TextWebInteraction.ReadSelectionAsync(_web)).Trim();
            if (generation != _selectionGeneration) return;
            if (_selection != text && string.IsNullOrEmpty(text))
            {
                _paletteRow.IsVisible = false;
                _matchedHighlight = null;
            }
            _selection = text;
            IsVisible = text.Length > 0;
        }
        finally { _reading = false; }
    }

    private async Task<string> CurrentSelectionAsync()
    {
        var live = (await TextWebInteraction.ReadSelectionAsync(_web)).Trim();
        return live.Length > 0 ? live : _selection;
    }
}

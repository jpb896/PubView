using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Text;
using Microsoft.Graphics.Canvas.UI.Xaml;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using PubView.Core.Pub;
using Windows.Foundation;
using Windows.UI;

namespace PubView.Controls;

/// <summary>
/// Native WinUI 3 control that renders a Publisher document with Win2D. Pages are laid out vertically in a
/// <see cref="CanvasVirtualControl"/> so only visible regions are drawn.
/// </summary>
public sealed class PubViewControl : UserControl
{
    private const double PageGap = 16;

    private readonly Grid _root = new();
    private readonly ScrollViewer _scroll = new()
    {
        HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        ZoomMode = ZoomMode.Disabled,
    };
    private readonly CanvasVirtualControl _canvas = new() { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top };
    private readonly TextBox _editor = new() { Visibility = Visibility.Collapsed, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap };
    private readonly Canvas _overlay = new();

    private double _zoom = 1.0;
    private PubShape? _editing;

    public PubViewControl()
    {
        _canvas.ClearColor = Color.FromArgb(255, 230, 230, 230);
        _canvas.RegionsInvalidated += OnRegionsInvalidated;
        _canvas.PointerPressed += OnPointerPressed;
        _canvas.DoubleTapped += OnDoubleTapped;
        _editor.LostFocus += (_, _) => CommitEdit();

        _scroll.Content = _canvas;
        _overlay.Children.Add(_editor);
        _root.Children.Add(_scroll);
        _root.Children.Add(_overlay);
        Content = _root;
    }

    // ------------------------------------------------------------------ API

    public PubFile? File { get; private set; }
    public PubDocument? Document => File?.Document;
    public PubShape? SelectedShape { get; private set; }
    public event EventHandler? DocumentChanged;

    public double Zoom
    {
        get => _zoom;
        set
        {
            _zoom = Math.Clamp(value, 0.1, 8.0);
            UpdateLayout_();
        }
    }

    public int PageCount => Document?.Pages.Count ?? 0;

    public void Load(Stream stream) => Attach(PubFile.Load(stream));
    public void Load(byte[] bytes) => Attach(PubFile.Load(bytes));

    public void Save(Stream output) => File?.Save(output);

    public void ScrollToPage(int index)
    {
        if (Document == null || index < 0 || index >= PageCount) return;
        _scroll.ChangeView(null, PageTop(index), null);
    }

    private void Attach(PubFile file)
    {
        File = file;
        SelectedShape = null;
        UpdateLayout_();
        DocumentChanged?.Invoke(this, EventArgs.Empty);
    }

    // ------------------------------------------------------------------ layout

    private double PageWidthDips => Document == null ? 0 : Emu.ToDips(Document.PageWidth) * _zoom;
    private double PageHeightDips => Document == null ? 0 : Emu.ToDips(Document.PageHeight) * _zoom;
    private double PageTop(int index) => PageGap + index * (PageHeightDips + PageGap);

    private void UpdateLayout_()
    {
        if (Document == null) return;
        _canvas.Width = PageWidthDips + 2 * PageGap;
        _canvas.Height = PageGap + PageCount * (PageHeightDips + PageGap);
        _canvas.Invalidate();
    }

    // ------------------------------------------------------------------ rendering

    private void OnRegionsInvalidated(CanvasVirtualControl sender, CanvasRegionsInvalidatedEventArgs args)
    {
        foreach (var region in args.InvalidatedRegions)
        {
            using var ds = sender.CreateDrawingSession(region);
            ds.Clear(Color.FromArgb(255, 230, 230, 230));
            if (Document == null) continue;

            for (int p = 0; p < PageCount; p++)
            {
                double top = PageTop(p);
                var pageRect = new Rect(PageGap, top, PageWidthDips, PageHeightDips);
                if (!pageRect.IntersectsWith(region)) continue;

                ds.FillRectangle(new Rect(pageRect.X + 3, pageRect.Y + 3, pageRect.Width, pageRect.Height), Color.FromArgb(40, 0, 0, 0));
                ds.FillRectangle(pageRect, Colors.White);

                foreach (var shape in Document.Pages[p].Shapes)
                    DrawShape(ds, shape, pageRect);
            }
        }
    }

    private Rect ShapeRect(PubShape s, Rect page) => new(
        page.X + Emu.ToDips(s.Bounds.X) * _zoom,
        page.Y + Emu.ToDips(s.Bounds.Y) * _zoom,
        Emu.ToDips(s.Bounds.Width) * _zoom,
        Emu.ToDips(s.Bounds.Height) * _zoom);

    private void DrawShape(CanvasDrawingSession ds, PubShape shape, Rect page)
    {
        var r = ShapeRect(shape, page);
        if (!string.IsNullOrEmpty(shape.Text))
        {
            using var format = new CanvasTextFormat { FontSize = (float)(12 * _zoom), WordWrapping = CanvasWordWrapping.Wrap };
            ds.DrawText(shape.Text, r, Colors.Black, format);
        }
        if (ReferenceEquals(shape, SelectedShape))
            ds.DrawRectangle(r, Colors.DodgerBlue, 2);
    }

    // ------------------------------------------------------------------ input

    private (PubShape? shape, Rect rect) HitTest(Point p)
    {
        if (Document == null) return (null, default);
        for (int i = 0; i < PageCount; i++)
        {
            var page = new Rect(PageGap, PageTop(i), PageWidthDips, PageHeightDips);
            if (!page.Contains(p)) continue;
            // Topmost shape wins: iterate in reverse paint order.
            foreach (var s in Enumerable.Reverse(Document.Pages[i].Shapes))
            {
                var r = ShapeRect(s, page);
                if (r.Contains(p)) return (s, r);
            }
        }
        return (null, default);
    }

    private void OnPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        CommitEdit();
        var (shape, _) = HitTest(e.GetCurrentPoint(_canvas).Position);
        SelectedShape = shape;
        _canvas.Invalidate();
    }

    private void OnDoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        var (shape, rect) = HitTest(e.GetPosition(_canvas));
        if (shape == null || shape.Text == null) return;

        _editing = shape;
        // Overlay coordinates are relative to the scroll viewport, not the canvas.
        Canvas.SetLeft(_editor, rect.X - _scroll.HorizontalOffset);
        Canvas.SetTop(_editor, rect.Y - _scroll.VerticalOffset);
        _editor.Width = Math.Max(40, rect.Width);
        _editor.MinHeight = Math.Max(24, rect.Height);
        _editor.Text = shape.Text;
        _editor.Visibility = Visibility.Visible;
        _editor.Focus(FocusState.Programmatic);
    }

    private void CommitEdit()
    {
        if (_editing == null) return;
        if (_editing.Text != _editor.Text)
        {
            _editing.Text = _editor.Text;
            File?.MarkDirty();
            DocumentChanged?.Invoke(this, EventArgs.Empty);
        }
        _editing = null;
        _editor.Visibility = Visibility.Collapsed;
        _canvas.Invalidate();
    }
}

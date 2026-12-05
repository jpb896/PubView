using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using PubView.Core.Pub;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace PubView.Sample;

public sealed partial class MainWindow : Window
{
    private int _page;
    private byte[]? _bytes;
    private string? _name;

    public MainWindow()
    {
        InitializeComponent();
        Viewer.SelectionChanged += (_, _) => ShowSelection();
        Viewer.DocumentChanged += (_, _) => ShowDocument();
    }

    // ------------------------------------------------------------ opening

    private async void OnOpen(object sender, RoutedEventArgs e)
    {
        var picker = new FileOpenPicker();
        InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(this));
        picker.FileTypeFilter.Add(".pub");
        var file = await picker.PickSingleFileAsync();
        if (file != null) await OpenAsync(file);
    }

    private void OnDragOver(object sender, DragEventArgs e) =>
        e.AcceptedOperation = e.DataView.Contains(StandardDataFormats.StorageItems) ? DataPackageOperation.Copy : DataPackageOperation.None;

    private async void OnDrop(object sender, DragEventArgs e)
    {
        if (!e.DataView.Contains(StandardDataFormats.StorageItems)) return;
        var items = await e.DataView.GetStorageItemsAsync();
        if (items.FirstOrDefault(i => i is StorageFile f && f.FileType.Equals(".pub", StringComparison.OrdinalIgnoreCase)) is StorageFile file)
            await OpenAsync(file);
    }

    private async Task OpenAsync(StorageFile file)
    {
        try
        {
            var bytes = (await FileIO.ReadBufferAsync(file)).ToArray();
            Viewer.Load(bytes);
            _bytes = bytes;
            _name = file.Name;
            _page = 0;
            Title = $"PubView Sample - {file.Name}";
            SaveButton.IsEnabled = InspectButton.IsEnabled = true;
            UpdatePaging();
            StatusText.Text = $"Opened {file.Name} ({bytes.Length:N0} bytes)";
        }
        catch (Exception ex)
        {
            // Not a Publisher file, or a damaged compound file.
            StatusText.Text = "Could not open file: " + ex.Message;
        }
    }

    // ------------------------------------------------------------ view state

    private void ShowDocument()
    {
        var doc = Viewer.Document;
        if (doc == null) return;
        double w = doc.PageWidth / Emu.PerInch, h = doc.PageHeight / Emu.PerInch;
        int shapes = doc.Pages.Sum(p => p.Shapes.Count);
        DocInfo.Text = $"{doc.Pages.Count} page(s), {w:0.##} x {h:0.##} in\n{shapes} shape(s), {doc.Stories.Count} text stor{(doc.Stories.Count == 1 ? "y" : "ies")}\nFormat: {doc.Format}";
        WarningInfo.Text = doc.Warnings.Count == 0 ? "None" : string.Join("\n\n", doc.Warnings);
        ShowSelection();
    }

    private void ShowSelection()
    {
        var s = Viewer.SelectedShape;
        if (s == null)
        {
            ShapeInfo.Text = "Click a shape. Double-click a text frame to edit it.";
            return;
        }
        string bounds = s.HasBounds
            ? $"{s.Bounds.X / Emu.PerInch:0.##}, {s.Bounds.Y / Emu.PerInch:0.##} in, {s.Bounds.Width / Emu.PerInch:0.##} x {s.Bounds.Height / Emu.PerInch:0.##} in"
            : "unknown";
        string text = string.IsNullOrEmpty(s.Text) ? "" : "\n\n" + (s.Text.Length > 300 ? s.Text[..300] + "..." : s.Text);
        ShapeInfo.Text = $"{s.Kind}  (seq {s.SeqNum})\nBounds: {bounds}\nRotation: {s.RotationDegrees:0.#}{text}";
    }

    private void UpdatePaging()
    {
        int count = Viewer.PageCount;
        PrevButton.IsEnabled = _page > 0;
        NextButton.IsEnabled = _page < count - 1;
        ShowDocument();
    }

    private void OnPrev(object sender, RoutedEventArgs e) { _page = Math.Max(0, _page - 1); Viewer.ScrollToPage(_page); UpdatePaging(); }
    private void OnNext(object sender, RoutedEventArgs e) { _page = Math.Min(Viewer.PageCount - 1, _page + 1); Viewer.ScrollToPage(_page); UpdatePaging(); }

    private void OnZoomChanged(object sender, Microsoft.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs e)
    {
        if (ZoomText == null) return;
        ZoomText.Text = $"{e.NewValue:0}%";
        Viewer.Zoom = e.NewValue / 100.0;
    }

    // ------------------------------------------------------------ save / inspect

    private async void OnSave(object sender, RoutedEventArgs e)
    {
        if (Viewer.File == null) return;
        byte[] data;
        try
        {
            data = Viewer.File.Save();
        }
        catch (NotSupportedException ex)
        {
            // Edits to the model cannot be written back yet; say so rather than losing them silently.
            await Message("Cannot save edits yet", ex.Message);
            return;
        }

        var picker = new FileSavePicker { SuggestedFileName = Path.GetFileNameWithoutExtension(_name) + " (copy)" };
        InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(this));
        picker.FileTypeChoices.Add("Publisher document", new List<string> { ".pub" });
        var target = await picker.PickSaveFileAsync();
        if (target == null) return;
        await FileIO.WriteBytesAsync(target, data);
        StatusText.Text = $"Saved {target.Name}";
    }

    private async void OnInspect(object sender, RoutedEventArgs e)
    {
        if (_bytes == null) return;
        string dump;
        try { dump = PubInspector.DumpContents(_bytes); }
        catch (Exception ex) { dump = "Inspector failed: " + ex.Message; }

        var box = new TextBox
        {
            Text = dump, IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.NoWrap,
            FontFamily = new Microsoft.UI.Xaml.Media.FontFamily("Consolas"), MinWidth = 640, MinHeight = 400,
        };
        ScrollViewer.SetHorizontalScrollBarVisibility(box, ScrollBarVisibility.Auto);
        ScrollViewer.SetVerticalScrollBarVisibility(box, ScrollBarVisibility.Auto);
        await new ContentDialog { XamlRoot = Content.XamlRoot, Title = "Contents chunk directory", Content = box, CloseButtonText = "Close" }.ShowAsync();
    }

    private async Task Message(string title, string body) =>
        await new ContentDialog { XamlRoot = Content.XamlRoot, Title = title, Content = new TextBlock { Text = body, TextWrapping = TextWrapping.Wrap }, CloseButtonText = "OK" }.ShowAsync();
}

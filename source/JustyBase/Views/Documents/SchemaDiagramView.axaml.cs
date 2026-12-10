using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using JustyBase.Services.Schema;
using JustyBase.ViewModels.Documents;

namespace JustyBase.Views.Documents;

public partial class SchemaDiagramView : UserControl
{
    public SchemaDiagramView()
    {
        InitializeComponent();
        diagramControl.LayoutChanged += (_, _) =>
            (DataContext as SchemaDiagramDocumentViewModel)?.SaveLayout();
    }

    private SchemaDiagramDocumentViewModel? ViewModel => DataContext as SchemaDiagramDocumentViewModel;

    private async void ExportDbml_Click(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (ViewModel is not { } viewModel)
        {
            return;
        }

        string content = SchemaDiagramExport.BuildDbml(viewModel.Tables, viewModel.ForeignKeys, viewModel.Title);
        await SaveTextAsync("schema-diagram.dbml", content, "dbml", "DBML diagram");
    }

    private async void ExportSvg_Click(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (ViewModel is not { } viewModel)
        {
            return;
        }

        string content = SchemaDiagramExport.BuildSvg(viewModel.Tables, viewModel.ForeignKeys, viewModel.CanvasWidth, viewModel.CanvasHeight);
        await SaveTextAsync("schema-diagram.svg", content, "svg", "SVG diagram");
    }

    [Obsolete]
    private async void ExportPng_Click(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (ViewModel is not { } viewModel || viewModel.Tables.Count == 0)
        {
            return;
        }

        double width = viewModel.CanvasWidth > 0 ? viewModel.CanvasWidth : viewModel.Tables.Max(static t => t.X + t.Width);
        double height = viewModel.CanvasHeight > 0 ? viewModel.CanvasHeight : viewModel.Tables.Max(static t => t.Y + t.Height);
        const double maxExportDimension = 16000;
        double scale = Math.Min(1, Math.Min(
            maxExportDimension / Math.Max(1, width),
            maxExportDimension / Math.Max(1, height)));
        var pixelSize = new PixelSize(
            Math.Max(1, (int)Math.Ceiling(width * scale)),
            Math.Max(1, (int)Math.Ceiling(height * scale)));

        var offscreen = new SchemaDiagramControl
        {
            Tables = viewModel.Tables,
            ForeignKeys = viewModel.ForeignKeys,
            Width = width,
            Height = height
        };
        offscreen.Arrange(new Rect(0, 0, width, height));
        offscreen.PrepareForExport();

        using var bitmap = new RenderTargetBitmap(pixelSize);
        using (DrawingContext drawingContext = bitmap.CreateDrawingContext())
        {
            if (scale < 1)
            {
                using (drawingContext.PushTransform(Matrix.CreateScale(scale, scale)))
                {
                    offscreen.Render(drawingContext);
                }
            }
            else
            {
                offscreen.Render(drawingContext);
            }
        }

        IStorageFile? file = await PickSaveFileAsync("schema-diagram.png", "png", "PNG diagram");
        if (file is null)
        {
            return;
        }

        await using Stream stream = await file.OpenWriteAsync();
        bitmap.Save(stream);
    }

    private async Task SaveTextAsync(string suggestedFileName, string content, string extension, string filterName)
    {
        IStorageFile? file = await PickSaveFileAsync(suggestedFileName, extension, filterName);
        if (file is null)
        {
            return;
        }

        await using Stream stream = await file.OpenWriteAsync();
        using var writer = new StreamWriter(stream);
        await writer.WriteAsync(content);
    }

    private async Task<IStorageFile?> PickSaveFileAsync(string suggestedFileName, string extension, string filterName)
    {
        IStorageProvider? storageProvider = TopLevel.GetTopLevel(this)?.StorageProvider;
        if (storageProvider is null)
        {
            return null;
        }

        return await storageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            FileTypeChoices = [new FilePickerFileType(filterName) { Patterns = [$"*.{extension}"] }],
            DefaultExtension = extension,
            SuggestedFileName = suggestedFileName,
            ShowOverwritePrompt = true
        });
    }
}

using Microsoft.Win32;

namespace InkFlow.App.Services;

public interface IFileDialogService
{
    string? ShowSaveDocumentDialog(string defaultFileName);
    string? ShowOpenDocumentDialog();
    string? ShowExportPngDialog(string defaultFileName);
    string? ShowSelectFolderDialog(string title);
}

public sealed class WpfFileDialogService : IFileDialogService
{
    public string? ShowSaveDocumentDialog(string defaultFileName)
    {
        var dialog = new SaveFileDialog
        {
            Title = "保存 InkFlow 白板文档",
            Filter = "InkFlow 白板文档 (*.inkflow.json)|*.inkflow.json|JSON 文件 (*.json)|*.json",
            DefaultExt = ".inkflow.json",
            FileName = defaultFileName,
            AddExtension = true
        };

        return dialog.ShowDialog() == true ? dialog.FileName : null;
    }

    public string? ShowOpenDocumentDialog()
    {
        var dialog = new OpenFileDialog
        {
            Title = "打开 InkFlow 白板文档",
            Filter = "InkFlow 白板文档 (*.inkflow.json;*.json)|*.inkflow.json;*.json|所有文件 (*.*)|*.*",
            CheckFileExists = true
        };

        return dialog.ShowDialog() == true ? dialog.FileName : null;
    }

    public string? ShowExportPngDialog(string defaultFileName)
    {
        var dialog = new SaveFileDialog
        {
            Title = "导出当前页为 PNG 图片",
            Filter = "PNG 图片 (*.png)|*.png",
            DefaultExt = ".png",
            FileName = defaultFileName,
            AddExtension = true
        };

        return dialog.ShowDialog() == true ? dialog.FileName : null;
    }

    public string? ShowSelectFolderDialog(string title)
    {
        var dialog = new OpenFolderDialog
        {
            Title = title,
            Multiselect = false
        };

        return dialog.ShowDialog() == true ? dialog.FolderName : null;
    }
}

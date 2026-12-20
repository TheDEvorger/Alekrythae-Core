using System.Threading.Tasks;
using System.Windows;
using Microsoft.Win32;

namespace AlekrythaeCore.Transfer;

internal sealed class TransferFilePicker(Window owner) : ITransferFilePicker
{
    public async Task<string?> SelectExportPathAsync(string suggestedName) => await owner.Dispatcher.InvokeAsync(() =>
    {
        var dialog = new SaveFileDialog
        {
            Title = "Ałek’ryŧhæ Verisini Dışarı Aktar",
            FileName = suggestedName,
            DefaultExt = ".alekdata",
            AddExtension = true,
            OverwritePrompt = true,
            Filter = "Ałek’ryŧhæ veri kasası (*.alekdata)|*.alekdata"
        };
        return dialog.ShowDialog(owner) == true ? dialog.FileName : null;
    });

    public async Task<string?> SelectImportPathAsync() => await owner.Dispatcher.InvokeAsync(() =>
    {
        var dialog = new OpenFileDialog
        {
            Title = "Ałek’ryŧhæ Verisini İçeri Aktar",
            Multiselect = false,
            CheckFileExists = true,
            Filter = "Desteklenen veri (*.alekdata;*.zip;*.db;*.json)|*.alekdata;*.zip;*.db;*.json|" +
                "Ałek’ryŧhæ veri kasası (*.alekdata)|*.alekdata|Eski Meggy paketi (*.zip)|*.zip|" +
                "SQLite verisi (*.db)|*.db|Eski JSON verisi (*.json)|*.json"
        };
        return dialog.ShowDialog(owner) == true ? dialog.FileName : null;
    });
}

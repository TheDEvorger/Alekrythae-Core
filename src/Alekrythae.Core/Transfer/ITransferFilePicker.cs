using System.Threading.Tasks;

namespace AlekrythaeCore.Transfer;

internal interface ITransferFilePicker
{
    Task<string?> SelectExportPathAsync(string suggestedName);
    Task<string?> SelectImportPathAsync();
}

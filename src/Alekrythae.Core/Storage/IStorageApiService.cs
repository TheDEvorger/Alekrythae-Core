using System.Text.Json;
namespace AlekrythaeCore.Storage;

internal interface IStorageApiService
{
    bool TryHandleApi(string operation, JsonElement payload, out object result);
}

using System.Threading.Tasks;

namespace Disassembler.Services;

public sealed class NullFilePickerService : IFilePickerService
{
    public Task<string?> OpenFileAsync()
    {
        return Task.FromResult<string?>(null);
    }
}

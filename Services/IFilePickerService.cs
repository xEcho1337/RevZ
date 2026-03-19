using System.Threading.Tasks;

namespace Disassembler.Services;

public interface IFilePickerService
{
    Task<string?> OpenFileAsync();
}

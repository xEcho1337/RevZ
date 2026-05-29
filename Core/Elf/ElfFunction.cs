namespace Revbro.Core.Elf;

public class ElfFunction(string name, ulong address, int section)
{
    public string Name { get; } = name;
    public ulong Address { get; } = address;
    public int SectionIdx { get; } = section;
}

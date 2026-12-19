using SamLoader.Core.Fus;

namespace SamLoader.Tests;

public class SparseFileTests
{
    [Fact]
    public void MarksNewFileSparseOnNtfs()
    {
        var path = Path.Combine(Path.GetTempPath(), $"sft-sparse-{Guid.NewGuid():N}.part");
        try
        {
            Assert.True(SparseFile.TryMarkSparse(path));
            Assert.True(File.GetAttributes(path).HasFlag(FileAttributes.SparseFile));
        }
        finally
        {
            File.Delete(path);
        }
    }
}

using AcmvDoc.Core.Export;
using Xunit;

namespace AcmvDoc.Core.Tests;

public sealed class ExportFolderTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("acmv_export_").FullName;
    private readonly string _model;
    private readonly string _documents;

    public ExportFolderTests()
    {
        _model = Directory.CreateDirectory(Path.Combine(_root, "model")).FullName;
        _documents = Directory.CreateDirectory(Path.Combine(_root, "documents")).FullName;
    }

    [Fact]
    public void RunPath_UsesFirstAvailableSuffix()
    {
        var time = new DateTimeOffset(2026, 1, 2, 20, 5, 6, TimeSpan.Zero);
        var path = Path.Combine(_root, "20260103_040506");
        Assert.Equal(path, ExportFolder.RunPath(_root, time));
        Directory.CreateDirectory(path);
        Assert.Equal(path + "_2", ExportFolder.RunPath(_root, time));
        Directory.CreateDirectory(path + "_2");
        Assert.Equal(path + "_3", ExportFolder.RunPath(_root, time));
    }

    private string ModelPath => Path.Combine(_model, "A.rvt");

    [Fact]
    public void Resolve_UsesModelFolder_AndLeavesNothingBehind()
    {
        var choice = ExportFolder.Resolve(ModelPath, "Out", [_documents]);

        Assert.Equal(Path.Combine(_model, "Out"), choice.FolderPath);
        Assert.Empty(choice.Note);
        Assert.Empty(Directory.GetFileSystemEntries(_model));
    }

    [Fact]
    public void Resolve_FallsBackToDocuments_WhenModelFolderIsReadOnly()
    {
        if (OperatingSystem.IsWindows())
            return; // Folder permissions are set the Unix way below.

        File.SetUnixFileMode(_model, UnixFileMode.UserRead | UnixFileMode.UserExecute);

        var choice = ExportFolder.Resolve(ModelPath, null, [_documents]);

        Assert.Equal(Path.Combine(_documents, ExportFolder.DefaultSubfolder), choice.FolderPath);
        Assert.Contains("read-only", choice.Note);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("BIM 360://Project/A.rvt")]
    public void Resolve_UsesDocumentsQuietly_WhenModelHasNoLocalFolder(string? modelPath)
    {
        var choice = ExportFolder.Resolve(modelPath, "Out", [_documents]);

        Assert.Equal(Path.Combine(_documents, "Out"), choice.FolderPath);
        Assert.Empty(choice.Note);
    }

    [Fact]
    public void Resolve_Throws_WhenNothingIsWritable() =>
        Assert.Throws<IOException>(() => ExportFolder.Resolve(null, "Out", [string.Empty]));

    [Fact]
    public void NearestExisting_ReturnsClosestParent()
    {
        Assert.Equal(_documents, ExportFolder.NearestExisting(Path.Combine(_documents, "x", "y")));
        Assert.Null(ExportFolder.NearestExisting(null));
    }

    public void Dispose()
    {
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(_model, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        Directory.Delete(_root, recursive: true);
    }
}

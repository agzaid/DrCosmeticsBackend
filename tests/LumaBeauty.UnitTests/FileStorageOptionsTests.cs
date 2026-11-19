using LumaBeauty.Domain.Files;
using LumaBeauty.Infrastructure.Storage;
using Microsoft.Extensions.Configuration;

namespace LumaBeauty.UnitTests;

/// <summary>
/// Where files live is one setting. These are the ways it can be written, and the ways it can be wrong: a wrong one
/// must stop the host at startup naming the setting, not surface as a failed upload weeks later.
/// </summary>
public sealed class FileStorageOptionsTests
{
    private static readonly string App = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "luma-app"));
    private static readonly string Data = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "luma-data"));

    private static FileStorageOptions Read(Dictionary<string, string?> settings) =>
        FileStorageOptions.FromConfiguration(
            new ConfigurationBuilder().AddInMemoryCollection(settings).Build(), App);

    private static Dictionary<string, string?> With(params (string Key, string? Value)[] settings) =>
        settings.ToDictionary(setting => $"{FileStorageOptions.SectionName}:{setting.Key}", setting => setting.Value);

    [Fact]
    public void Nothing_configured_means_images_and_documents_under_app_data_in_the_application_folder()
    {
        var options = Read(With());

        Assert.Equal(Path.Combine(App, "App_Data"), options.RootPath);
        Assert.Equal(Path.Combine(App, "App_Data", "images"), options.ImagesPath);
        Assert.Equal(Path.Combine(App, "App_Data", "documents"), options.DocumentsPath);
        Assert.Equal("/media", options.PublicBasePath);
    }

    [Fact]
    public void One_root_holds_both_folders_and_moving_it_moves_both()
    {
        var before = Read(With(("RootPath", Data)));
        var after = Read(With(("RootPath", Path.Combine(Data, "moved"))));

        Assert.Equal(Path.Combine(Data, "images"), before.ImagesPath);
        Assert.Equal(Path.Combine(Data, "documents"), before.DocumentsPath);
        Assert.Equal(Path.Combine(Data, "moved", "images"), after.ImagesPath);
        Assert.Equal(Path.Combine(Data, "moved", "documents"), after.DocumentsPath);
    }

    [Fact]
    public void Each_kind_of_file_has_its_own_folder()
    {
        var options = Read(With(("RootPath", Data)));

        Assert.Equal(options.ImagesPath, options.FolderFor(FileKind.Image));
        Assert.Equal(options.DocumentsPath, options.FolderFor(FileKind.Document));
        Assert.NotEqual(options.ImagesPath, options.DocumentsPath);
    }

    [Fact]
    public void A_relative_root_is_taken_from_the_application_folder()
    {
        Assert.Equal(Path.Combine(App, "storage", "images"), Read(With(("RootPath", "storage"))).ImagesPath);
    }

    [Fact]
    public void The_folder_names_can_be_chosen()
    {
        var options = Read(With(("RootPath", Data), ("ImagesFolder", "pictures"), ("DocumentsFolder", "papers")));

        Assert.Equal(Path.Combine(Data, "pictures"), options.ImagesPath);
        Assert.Equal(Path.Combine(Data, "papers"), options.DocumentsPath);
    }

    [Theory]
    [InlineData("..")]
    [InlineData(".")]
    [InlineData("a/b")]
    [InlineData(@"a\b")]
    [InlineData(@"C:\somewhere")]
    [InlineData("bad:name")]
    public void A_folder_name_that_is_not_one_folder_stops_startup_and_names_the_setting(string name)
    {
        var failure = Assert.Throws<InvalidOperationException>(() => Read(With(("RootPath", Data), ("ImagesFolder", name))));

        Assert.Contains("FileStorage:ImagesFolder", failure.Message);

        failure = Assert.Throws<InvalidOperationException>(() => Read(With(("RootPath", Data), ("DocumentsFolder", name))));

        Assert.Contains("FileStorage:DocumentsFolder", failure.Message);
    }

    [Fact]
    public void Images_and_documents_may_not_share_a_folder_because_one_is_public_and_the_other_is_not()
    {
        var failure = Assert.Throws<InvalidOperationException>(
            () => Read(With(("ImagesFolder", "files"), ("DocumentsFolder", "FILES"))));

        Assert.Contains("FileStorage:ImagesFolder", failure.Message);
        Assert.Contains("FileStorage:DocumentsFolder", failure.Message);
    }

    [Theory]
    [InlineData("/files", "/files")]
    [InlineData("/files/", "/files")]
    [InlineData(" /a/b// ", "/a/b")]
    public void The_public_path_is_stored_without_a_trailing_slash(string configured, string expected)
    {
        Assert.Equal(expected, Read(With(("PublicBasePath", configured))).PublicBasePath);
    }

    [Theory]
    [InlineData("media")]
    [InlineData("/")]
    [InlineData("https://cdn.example.com/media")]
    public void A_public_path_must_be_a_path_on_this_host(string configured)
    {
        var failure = Assert.Throws<InvalidOperationException>(() => Read(With(("PublicBasePath", configured))));

        Assert.Contains("FileStorage:PublicBasePath", failure.Message);
    }
}

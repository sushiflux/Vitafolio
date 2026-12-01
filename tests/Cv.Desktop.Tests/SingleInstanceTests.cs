using Cv.Desktop.Hosting;

namespace Cv.Desktop.Tests;

/// <summary>
/// A copy of the program that runs on its own data folder (<c>DATA_DIR</c>, e.g. the end-to-end suite) must not meet the installed program: it
/// must neither hand over to it (which would bring the user's window to the front) nor block it. Normal use keeps the plain names.
/// </summary>
public sealed class SingleInstanceTests
{
    private static string TempFolder() => Path.Combine(Path.GetTempPath(), "cv-instance-tests", Guid.NewGuid().ToString("N"));

    [Fact]
    public void Without_a_data_folder_the_ids_are_the_plain_ones()
    {
        Assert.Equal(SingleInstance.Id(dev: false), SingleInstance.Id(dev: false, dataDirectory: null));
        Assert.Equal(SingleInstance.Id(dev: false), SingleInstance.Id(dev: false, dataDirectory: " "));
        Assert.EndsWith(".Desktop", SingleInstance.Id(dev: false));
        Assert.EndsWith(".Desktop.Dev", SingleInstance.Id(dev: true));
    }

    [Fact]
    public void A_named_data_folder_gets_an_id_of_its_own_that_differs_from_the_installed_programs()
    {
        var folder = TempFolder();

        var id = SingleInstance.Id(dev: false, folder);

        Assert.NotEqual(SingleInstance.Id(dev: false), id);
        Assert.StartsWith(SingleInstance.Id(dev: false) + ".", id);
        Assert.NotEqual(SingleInstance.Id(dev: true, folder), id);
        Assert.NotEqual(SingleInstance.Id(dev: false, TempFolder()), id);
    }

    [Fact]
    public void The_same_folder_gives_the_same_id_however_it_is_written()
    {
        var folder = TempFolder();

        Assert.Equal(SingleInstance.Id(dev: false, folder), SingleInstance.Id(dev: false, folder + Path.DirectorySeparatorChar));
        Assert.Equal(SingleInstance.Id(dev: false, folder), SingleInstance.Id(dev: false, folder.ToUpperInvariant()));
        Assert.Equal(SingleInstance.Id(dev: false, folder), SingleInstance.Id(dev: false, Path.Combine(folder, "sub", "..")));
    }

    [Fact]
    public void Two_test_copies_on_different_folders_run_side_by_side_but_not_on_the_same_folder()
    {
        var first = TempFolder();
        var second = TempFolder();

        using var one = SingleInstance.TryAcquire(dev: false, first);
        using var other = SingleInstance.TryAcquire(dev: false, second);

        Assert.NotNull(one);
        Assert.NotNull(other);
        // A named mutex is re-entrant for the thread that owns it, so "a second copy" has to try from another thread (a real second copy is another process)
        Assert.False(AcquiresOnAnotherThread(first));
        Assert.True(AcquiresOnAnotherThread(TempFolder()));
    }

    private static bool AcquiresOnAnotherThread(string folder)
    {
        var acquired = false;
        var thread = new Thread(() =>
        {
            using var instance = SingleInstance.TryAcquire(dev: false, folder);
            acquired = instance is not null;
        });
        thread.Start();
        thread.Join();
        return acquired;
    }

    [Fact]
    public void The_data_folder_override_is_the_full_path_of_the_variable()
    {
        var folder = TempFolder();
        var previous = Environment.GetEnvironmentVariable("DATA_DIR");
        try
        {
            Environment.SetEnvironmentVariable("DATA_DIR", "  " + folder + "  ");
            Assert.Equal(Path.GetFullPath(folder), DesktopPaths.DataDirectoryOverride());
            Environment.SetEnvironmentVariable("DATA_DIR", " ");
            Assert.Null(DesktopPaths.DataDirectoryOverride());
            Environment.SetEnvironmentVariable("DATA_DIR", null);
            Assert.Null(DesktopPaths.DataDirectoryOverride());
        }
        finally
        {
            Environment.SetEnvironmentVariable("DATA_DIR", previous);
        }
    }
}

using System.IO;
using System.Runtime.InteropServices;
using Toolbox.Support;

namespace Toolbox.Tests;

/// <summary>
/// The app's icon. For six releases the project named an icon file that
/// nobody had made, on a condition that kept the build quiet about it, and
/// every copy went out with the blank icon Windows gives a program that has
/// none. These hold the file, the program built from it and the installer
/// to it.
/// </summary>
public sealed class AppIconTests
{
    /// <summary>What Windows asks an icon for, from a title bar at 100 % to
    /// the largest tile.</summary>
    private static readonly int[] Sizes = [16, 20, 24, 32, 40, 48, 64, 96, 128, 256];

    private sealed record Picture(int Size, int Bits, byte[] Data)
    {
        public bool IsPng => Data.Length > 8 && Data[0] == 0x89 && Data[1] == 0x50 && Data[2] == 0x4E && Data[3] == 0x47;

        /// <summary>How solid a pixel is, counted from the top left. Only of
        /// a picture kept as a plain bitmap: 40 bytes of header, then the
        /// rows from the bottom up, four bytes a pixel.</summary>
        public byte Alpha(int x, int y) => Data[40 + (((Size - 1 - y) * Size) + x) * 4 + 3];
    }

    [Fact]
    public void TheIconHoldsEverySizeWindowsAsksFor()
    {
        var pictures = Pictures();
        Assert.Equal(Sizes, pictures.Select(picture => picture.Size).Order());
        Assert.All(pictures, picture => Assert.Equal(32, picture.Bits));
        // The largest as a PNG, which is how Windows wants it; the others as
        // plain bitmaps, which everything reads.
        Assert.All(pictures, picture => Assert.Equal(picture.Size == 256, picture.IsPng));
    }

    [Fact]
    public void TheIconFillsItsSquare()
    {
        // The Mac's picture stands in a clear margin, a tenth of it on every
        // side. Left in, the icon would be that much smaller than its
        // neighbours on the taskbar.
        foreach (var picture in Pictures().Where(picture => !picture.IsPng))
        {
            var last = picture.Size - 1;
            var middle = picture.Size / 2;
            Assert.Equal(255, picture.Alpha(middle, 0));
            Assert.Equal(255, picture.Alpha(middle, last));
            Assert.Equal(255, picture.Alpha(0, middle));
            Assert.Equal(255, picture.Alpha(last, middle));
            Assert.Equal(255, picture.Alpha(middle, middle));
            // Round corners: nothing in the corner itself.
            Assert.Equal(0, picture.Alpha(0, 0));
            Assert.Equal(0, picture.Alpha(last, last));
        }
    }

    [Fact]
    public void TheProgramCarriesTheIcon()
    {
        // The compiler puts the icon into Toolbox.dll, and the build copies
        // it from there into Toolbox.exe, which is what Windows shows.
        var program = typeof(InstalledCopy).Assembly.Location;
        Assert.Equal(Sizes, IconSizesIn(program).Order());
    }

    [Fact]
    public void TheInstallerCarriesTheIcon()
    {
        var root = RepositoryRoot();
        Assert.Contains("SetupIconFile={#Icon}", File.ReadAllText(Path.Combine(root, "tools", "installer", "Toolbox.iss")));
        Assert.Contains("\"--define=Icon=$icon\"", File.ReadAllText(Path.Combine(root, "tools", "build.ps1")));
    }

    private static List<Picture> Pictures()
    {
        var file = File.ReadAllBytes(Path.Combine(RepositoryRoot(), "app", "Toolbox", "Icon", "Toolbox.ico"));
        Assert.Equal(0, BitConverter.ToUInt16(file, 0));
        Assert.Equal(1, BitConverter.ToUInt16(file, 2));
        var pictures = new List<Picture>();
        for (var index = 0; index < BitConverter.ToUInt16(file, 4); index++)
        {
            var entry = 6 + 16 * index;
            // A size of 256 is written as 0: the field is one byte.
            var width = file[entry] == 0 ? 256 : file[entry];
            var height = file[entry + 1] == 0 ? 256 : file[entry + 1];
            Assert.Equal(width, height);
            var length = BitConverter.ToInt32(file, entry + 8);
            var offset = BitConverter.ToInt32(file, entry + 12);
            pictures.Add(new Picture(width, BitConverter.ToUInt16(file, entry + 6), file.AsSpan(offset, length).ToArray()));
        }
        return pictures;
    }

    /// <summary>The sizes of the icon a program file carries: of its first
    /// group of icons, which is the one Windows shows for the file.</summary>
    private static List<int> IconSizesIn(string program)
    {
        const uint asData = 0x00000002 | 0x00000020;
        var groupIcon = new IntPtr(14);
        var module = LoadLibraryEx(program, IntPtr.Zero, asData);
        Assert.True(module != IntPtr.Zero, $"{program} could not be read");
        try
        {
            var names = new List<IntPtr>();
            EnumResourceNames(module, groupIcon, (_, _, name, _) => { names.Add(name); return true; }, IntPtr.Zero);
            var sizes = new List<int>();
            if (names.Count == 0) return sizes;

            var found = FindResource(module, names[0], groupIcon);
            var group = new byte[SizeofResource(module, found)];
            Marshal.Copy(LockResource(LoadResource(module, found)), group, 0, group.Length);
            for (var index = 0; index < BitConverter.ToUInt16(group, 4); index++)
            {
                var width = group[6 + 14 * index];
                sizes.Add(width == 0 ? 256 : width);
            }
            return sizes;
        }
        finally
        {
            FreeLibrary(module);
        }
    }

    private delegate bool ResourceName(IntPtr module, IntPtr type, IntPtr name, IntPtr parameter);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr LoadLibraryEx(string file, IntPtr reserved, uint flags);

    [DllImport("kernel32.dll")]
    private static extern bool FreeLibrary(IntPtr module);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern bool EnumResourceNames(IntPtr module, IntPtr type, ResourceName each, IntPtr parameter);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindResource(IntPtr module, IntPtr name, IntPtr type);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LoadResource(IntPtr module, IntPtr resource);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LockResource(IntPtr loaded);

    [DllImport("kernel32.dll")]
    private static extern int SizeofResource(IntPtr module, IntPtr resource);

    private static string RepositoryRoot()
    {
        for (var folder = new DirectoryInfo(AppContext.BaseDirectory); folder is not null; folder = folder.Parent)
        {
            if (File.Exists(Path.Combine(folder.FullName, "VERSION")) && Directory.Exists(Path.Combine(folder.FullName, "tools"))) return folder.FullName;
        }
        throw new InvalidOperationException("the tests do not run from inside the repository");
    }
}

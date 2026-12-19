using WmpDark.Metadata;

string music = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Music");
string album = Path.Combine(music, "A y A", "CD Rips", "Regocíjate");
string? audio = Directory.Exists(album)
    ? Directory.EnumerateFiles(album, "*.wav").FirstOrDefault()
    : null;

// CanWrite is what decides whether the app shows its permission banner.
Console.WriteLine("CanWrite(album) = " + FolderAccess.CanWrite(album) + "   <- drives the banner");
Console.WriteLine("CanWrite(Music) = " + FolderAccess.CanWrite(music));
Console.WriteLine("CanWrite(TEMP)  = " + FolderAccess.CanWrite(Path.GetTempPath()));
Console.WriteLine();

if (audio is not null)
{
    try
    {
        using var stream = new FileStream(audio, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite);
        Console.WriteLine("open existing track read/write: OK");
    }
    catch (Exception ex)
    {
        Console.WriteLine("open existing track read/write: " + ex.GetType().Name +
                          " · IsBlocked(path)=" + FolderAccess.IsBlocked(ex, audio));
    }

    // The shape a refused tag save takes when Windows answers "not found" for a file that is
    // obviously there: it must count as a block, while a genuinely absent file must not.
    var refused = new FileNotFoundException("Could not find file", audio);
    Console.WriteLine("IsBlocked(FileNotFound, existing file) = " + FolderAccess.IsBlocked(refused, audio));
    Console.WriteLine("IsBlocked(FileNotFound, absent file)   = " + FolderAccess.IsBlocked(refused, audio + ".gone"));
}

Console.WriteLine();
Console.WriteLine("Message shown to the user: " + FolderAccess.Blocked);

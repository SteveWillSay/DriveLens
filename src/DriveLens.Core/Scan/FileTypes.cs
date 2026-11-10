using System.Collections.Frozen;

namespace DriveLens.Core.Scan;

public enum FileCategory
{
    Video,
    Images,
    Audio,
    Documents,
    Archives,
    Apps,
    Code,
    Other,
}

/// <summary>Totals for one file extension across a scan.</summary>
public sealed class ExtensionStat
{
    public required string Extension { get; init; }
    public FileCategory Category { get; init; }
    public long Count { get; set; }
    public long Size { get; set; }
    public long Allocated { get; set; }
}

public static class FileTypes
{
    private static readonly FrozenDictionary<string, FileCategory> Map = Build();

    public static FileCategory Categorize(string extension) =>
        Map.TryGetValue(extension, out var category) ? category : FileCategory.Other;

    public static string DisplayName(FileCategory category) => category switch
    {
        FileCategory.Video => "Video",
        FileCategory.Images => "Images",
        FileCategory.Audio => "Audio",
        FileCategory.Documents => "Documents",
        FileCategory.Archives => "Archives and disk images",
        FileCategory.Apps => "Apps and system",
        FileCategory.Code => "Code and data",
        _ => "Other",
    };

    private static FrozenDictionary<string, FileCategory> Build()
    {
        var map = new Dictionary<string, FileCategory>(StringComparer.OrdinalIgnoreCase);
        void Add(FileCategory category, string extensions)
        {
            foreach (var ext in extensions.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                map["." + ext] = category;
        }

        Add(FileCategory.Video, "mp4 mkv avi mov wmv flv webm m4v mpg mpeg ts m2ts mts vob 3gp ogv divx rmvb asf");
        Add(FileCategory.Images, "jpg jpeg png gif bmp tif tiff webp heic heif avif raw cr2 cr3 nef arw dng orf rw2 psd psb ai svg ico jxl tga exr hdr xcf");
        Add(FileCategory.Audio, "mp3 flac wav aac ogg m4a wma opus aiff aif ape alac mid midi amr");
        Add(FileCategory.Documents, "pdf doc docx docm xls xlsx xlsm xlsb ppt pptx pps ppsx txt rtf odt ods odp md csv epub mobi azw3 one pages numbers key pst ost msg eml xps djvu");
        Add(FileCategory.Archives, "zip rar 7z tar gz tgz bz2 xz zst lz4 cab iso img wim esd vhd vhdx vmdk vdi qcow2 dmg pkg deb rpm apk arc");
        Add(FileCategory.Apps, "exe dll sys msi msix msixbundle appx appxbundle msp mui ocx drv cpl efi scr com winmd cat inf manifest lnk pak bin dat etl log tmp dmp pdb nupkg vsix rom sav");
        Add(FileCategory.Code, "js mjs cjs ts tsx jsx json xml html htm css scss cs vb fs cpp c h hpp py pyc java kt go rs rb php pl lua swift sql db sqlite sqlite3 mdf ldf yaml yml toml ini cfg conf ps1 psm1 bat cmd sh map obj lib a so o class jar war wasm node ipynb parquet resx xaml");
        return map.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);
    }
}

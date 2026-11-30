# DriveLens

A Windows app that shows what is filling your drives and how healthy they are.

![The Storage screen: a drive's folders listed biggest first, above a map of the same folders](docs/screenshots/storage.png)

- **Storage** – scans a drive or folder and lists every folder biggest-first, with its share of
  the parent, size, size on disk, file and folder counts and last-modified date. Empty folders
  are tagged, and there are extra tabs for the largest files, a breakdown by file type, and a
  list of every empty folder. A treemap (the **Map** button) draws the same folders as blocks
  sized by their share: it sits beside the list on wide windows and beneath it on narrow ones.
  Click a block to find that folder in the list; double-click to map just that folder.
- **Drive health** – reads SMART data from each physical disk: an overall verdict, temperature,
  power-on time, lifetime reads/writes, wear, and the full attribute table.

<p>
  <img src="docs/screenshots/drive-health.png" width="49%" alt="Drive health for an NVMe SSD: a Good verdict, temperature, wear and lifetime totals">
  <img src="docs/screenshots/drive-health-caution.png" width="49%" alt="Light theme: a hard disk given a Caution verdict because sectors have been reallocated">
</p>
<p>
  <img src="docs/screenshots/search.png" width="49%" alt="Searching a scan for &quot;invoice&quot;: one folder and 70 files, biggest first">
  <img src="docs/screenshots/file-types.png" width="49%" alt="The File types tab: space used by each kind of file and each extension">
</p>

The screenshots show sample data (`DriveLens.exe --demo`), not a real PC.

## Install

Download the latest `DriveLens-Setup-x.y.z.exe` from the repository's
[Releases](https://github.com/SteveWillSay/DriveLens/releases) page and run it. It needs
nothing else installed (the .NET runtime is bundled) and works on 64-bit Windows 10 and 11.
Running a newer installer over an older version upgrades it in place.

The installer isn't kept in the source tree; `build.ps1` produces it in `dist\` (see Build below).

## Searching

The box at the right of the tabs (**Ctrl+F**) works on whichever tab is showing:

- **Folders** – finds folders and files by name across the whole scan and lists them biggest
  first. Folder matches are instant; file names are read back from disk, which takes a couple
  of seconds on a large drive and fills in as it goes. Double-click a result (or press Enter)
  to jump to it in the folder list.
- **Largest files, File types, Empty folders** – narrows the list as you type.

Plain text matches anywhere in a name. With `*` or `?` it becomes a whole-name pattern, so
`*.zip` means "ends in .zip". Esc clears the box.

## Deleting

Select a folder or file (several at once in the Largest files and Empty folders lists) and
press **Del**, use the **Delete** button at the bottom, or right-click and choose Delete.

- Everything goes to the **Recycle Bin**, through the same Windows machinery File Explorer
  uses, so it can be restored. The one exception is network locations, which have no Recycle
  Bin: there the app says so and asks for a permanent delete instead.
- You are always asked first, with the exact paths and how much they hold.
- Drives, the folder being scanned, links, and folders Windows or your account depend on
  (`Windows`, `Program Files`, your profile, Documents, and so on) can't be deleted from here.
  Things *inside* Windows, Program Files and ProgramData can, but with an extra warning.
- Afterwards the totals, the map and the lists update without a rescan. The File types tab is
  the exception and says when it is out of date.

## Administrator rights

DriveLens starts with normal rights. That is enough to scan almost everything and to read
SMART data from NVMe drives. Two things need **Restart as administrator** (top right):

- SMART data from SATA and USB drives — Windows only lets administrators send those commands.
- Folders Windows protects (System Volume Information, other users' profiles, and so on).

## Command line

```
DriveLens.exe [folder] [--view health] [--background] [--demo]
```

A folder (or drive) is scanned straight away. `--view health` opens on the Drive health
screen. `--background` opens the window behind everything else without taking keyboard
focus, which is handy when starting it from a script.

`--demo` fills the app with made-up drives, folders and SMART readings instead of this PC's,
for screenshots or for showing it to someone. Nothing is read from disk, deleting is switched
off, and your preferences are left alone. It needs version 1.0.1 or later.

## Build

Needs the .NET 10 SDK and, for the installer, Inno Setup 6.

```powershell
.\build.ps1
```

The installer lands in `dist\`. If the source is on a network share, pass
`-BuildDir C:\some\local\folder` so intermediate files stay on a local disk.

## Layout

| Path | What it is |
| --- | --- |
| `src\DriveLens.Core` | The scanner and the SMART reader. No UI. |
| `src\DriveLens` | The WPF app: themes, views, view-models. |
| `installer\DriveLens.iss` | Inno Setup script. |
| `tools\make-icon.ps1` | Regenerates `Assets\app.ico`. |
| `tools\take-screenshots.ps1` | Retakes the pictures in `docs\screenshots` from the `--demo` sample data. |

## How the scan works

Worker threads read directories in bulk straight from the file system (one kernel call returns
many entries with sizes and dates already attached), and add each folder's totals to all of its
parents as they go — which is why the tree fills in live. Only folders are held in memory; a
folder's files are listed from disk when you open its "files" row.

Known limits: junctions and symbolic links are shown but not followed, so nothing is counted
twice; files with several hard links (common under `Windows\WinSxS`) are counted once per link,
the same way File Explorer does.

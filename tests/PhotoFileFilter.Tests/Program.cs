using System.IO.Compression;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using PhotoFileFilter;
using PhotoFileFilter.Core;
using PhotoFileFilter.Features.Onboarding.Views;
using PhotoFileFilter.Features.Review.Controls;
using PhotoFileFilter.Features.Review.Models;
using PhotoFileFilter.Features.Review.Services;
using PhotoFileFilter.Features.Review.ViewModels;
using PhotoFileFilter.Features.Review.Views;
using PhotoFileFilter.Features.TxtFilter.Services;
using PhotoFileFilter.Features.TxtFilter.ViewModels;
using PhotoFileFilter.Features.TxtFilter.Views;
using PhotoFileFilter.Shared.Services;

internal static class Program
{
    private static int _passed;
    private static string _root = "";
    [STAThread]
    private static int Main()
    {
        var app = new Application();
        app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("/PhotoFileFilter;component/Shared/Resources/Styles.xaml", UriKind.Relative) });
        app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        var result = 0;
        app.Dispatcher.InvokeAsync(async () =>
        {
            try { await Run(); }
            catch (Exception e) { Console.Error.WriteLine(e); result = 1; }
            finally { app.Shutdown(); }
        });
        app.Run();
        return result;
    }
    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception("FAIL: " + message);
        Console.WriteLine("PASS: " + message); _passed++;
    }
    private static void Throws(Action action, string message)
    {
        try { action(); } catch (ArgumentException) { Check(true, message); return; }
        throw new Exception("FAIL: " + message);
    }
    private static string Write(string relative, string contents = "original-photo-data")
    {
        var path = Path.Combine(_root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, contents); return path;
    }
    private static string CreateTestExcelFile(string relative, (string SheetName, string[][] Rows)[] sheets)
    {
        var path = Path.Combine(_root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        if (File.Exists(path)) File.Delete(path);

        using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
        {
            var typesSb = new StringBuilder();
            typesSb.Append("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>\r\n");
            typesSb.Append("<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\">\r\n");
            typesSb.Append("  <Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/>\r\n");
            typesSb.Append("  <Default Extension=\"xml\" ContentType=\"application/xml\"/>\r\n");
            typesSb.Append("  <Override PartName=\"/xl/workbook.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml\"/>\r\n");
            for (var i = 0; i < sheets.Length; i++)
            {
                typesSb.Append($"  <Override PartName=\"/xl/worksheets/sheet{i + 1}.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml\"/>\r\n");
            }
            typesSb.Append("</Types>");
            WriteZipEntry(zip, "[Content_Types].xml", typesSb.ToString());

            WriteZipEntry(zip, "_rels/.rels",
                "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>\r\n" +
                "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">\r\n" +
                "  <Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument\" Target=\"xl/workbook.xml\"/>\r\n" +
                "</Relationships>");

            var wbRelsSb = new StringBuilder();
            wbRelsSb.Append("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>\r\n");
            wbRelsSb.Append("<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">\r\n");
            for (var i = 0; i < sheets.Length; i++)
            {
                wbRelsSb.Append($"  <Relationship Id=\"rId{i + 1}\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet\" Target=\"worksheets/sheet{i + 1}.xml\"/>\r\n");
            }
            wbRelsSb.Append("</Relationships>");
            WriteZipEntry(zip, "xl/_rels/workbook.xml.rels", wbRelsSb.ToString());

            var wbSb = new StringBuilder();
            wbSb.Append("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>\r\n");
            wbSb.Append("<workbook xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\">\r\n");
            wbSb.Append("  <sheets>\r\n");
            for (var i = 0; i < sheets.Length; i++)
            {
                wbSb.Append($"    <sheet name=\"{sheets[i].SheetName}\" sheetId=\"{i + 1}\" r:id=\"rId{i + 1}\"/>\r\n");
            }
            wbSb.Append("  </sheets>\r\n</workbook>");
            WriteZipEntry(zip, "xl/workbook.xml", wbSb.ToString());

            for (var i = 0; i < sheets.Length; i++)
            {
                var sheetSb = new StringBuilder();
                sheetSb.Append("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>\r\n");
                sheetSb.Append("<worksheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\">\r\n");
                sheetSb.Append("  <sheetData>\r\n");
                var rows = sheets[i].Rows;
                for (var r = 0; r < rows.Length; r++)
                {
                    sheetSb.Append($"    <row r=\"{r + 1}\">\r\n");
                    var cells = rows[r];
                    for (var c = 0; c < cells.Length; c++)
                    {
                        var colLetter = ExcelParserService.GetColumnLetter(c);
                        var cellRef = $"{colLetter}{r + 1}";
                        var val = cells[c];
                        if (double.TryParse(val, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out _))
                        {
                            sheetSb.Append($"      <c r=\"{cellRef}\"><v>{val}</v></c>\r\n");
                        }
                        else
                        {
                            sheetSb.Append($"      <c r=\"{cellRef}\" t=\"inlineStr\"><is><t>{System.Security.SecurityElement.Escape(val)}</t></is></c>\r\n");
                        }
                    }
                    sheetSb.Append("    </row>\r\n");
                }
                sheetSb.Append("  </sheetData>\r\n</worksheet>");
                WriteZipEntry(zip, $"xl/worksheets/sheet{i + 1}.xml", sheetSb.ToString());
            }
        }
        return path;

        static void WriteZipEntry(ZipArchive archive, string entryName, string content)
        {
            var entry = archive.CreateEntry(entryName);
            using var writer = new StreamWriter(entry.Open(), Encoding.UTF8);
            writer.Write(content);
        }
    }
    private static ScanResult Scan(string source, string[] names, bool recursive = true, bool ignore = true, string? exclude = null) =>
        new PhotoScannerService().Scan(new(source, names, ["JPG", "CR3"], ignore, recursive, exclude), null, CancellationToken.None);
    private static async Task Run()
    {
        _root = Path.Combine(Path.GetTempPath(), "PhotoFileFilter-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
        var parser = new TxtParserService();
        var parsed = parser.Parse("\uFEFFIMG_01.JPG, img_01.jpg\r\nIMG_02\tIMG_03.CR3", new());
        Check(parsed.Names.SequenceEqual(new[] { "IMG_01", "IMG_02", "IMG_03" }) && parsed.DuplicateCount == 1, "Mixed delimiters, BOM, case-insensitive deduplication, extension normalization");
        Check(parser.Parse("Family Photo.JPG\nSecond Photo", new(false, false, true)).Names[0] == "Family Photo", "Spaces preserved when space delimiter is disabled");
        Throws(() => parser.Parse("test", new(false, false, false)), "No delimiter rejected");
        Throws(() => parser.Parse(" , \r\n", new()), "Empty list rejected");
        Throws(() => parser.Parse("../IMG_01", new()), "Path traversal rejected in list");
        var utf16 = Write("utf16.txt"); File.WriteAllText(utf16, "Ảnh_01\r\nIMG_02", Encoding.Unicode);
        Check((await parser.ReadAsync(utf16, new(), default)).Names[0] == "Ảnh_01", "UTF-16 BOM and Vietnamese names supported");
        var excelParser = new ExcelParserService();
        var simpleExcel = CreateTestExcelFile("simple.xlsx", [("Sheet1", [["IMG_01.JPG"], ["img_01.jpg"], ["IMG_02.CR3"], ["1003"]])]);
        var simpleParsed = await parser.ReadAsync(simpleExcel, new ParseOptions(), default);
        Check(simpleParsed.Names.SequenceEqual(["IMG_01", "IMG_02", "1003"]) && simpleParsed.DuplicateCount == 1, "Excel .xlsx parsing with deduplication, numeric cell and extension normalization");
        var tableExcel = CreateTestExcelFile("table.xlsx", [("Selected", [["STT", "Tên ảnh", "Ghi chú"], ["1", "IMG_01.JPG", "Sửa da"], ["2", "IMG_02.CR3", "Lấy nét"], ["3", "IMG_03", "Chụp lại"]])]);
        var inspected = excelParser.Inspect(tableExcel);
        Check(inspected.Sheets[0].HasHeaderRow && inspected.Sheets[0].Columns[1].Header == "Tên ảnh" && inspected.Sheets[0].RecommendedColumnIndex == 1, "Excel inspection auto-detects header row, column titles, and recommended photo column");
        var columnParsed = excelParser.Read(tableExcel, new ParseOptions(SkipHeaderRow: true, ColumnIndex: 1));
        Check(columnParsed.Names.SequenceEqual(["IMG_01", "IMG_02", "IMG_03"]), "Excel target column extracts filenames while ignoring headers and note column");
        var multiSheetExcel = CreateTestExcelFile("multi.xlsx", [("Party", [["IMG_01"]]), ("Outdoor", [["IMG_02"]])]);
        Check((await parser.ReadAsync(multiSheetExcel, new ParseOptions(), default)).Names.Count == 2, "Excel parses all sheets when no sheet is specified");
        Check((await parser.ReadAsync(multiSheetExcel, new ParseOptions(SheetName: "Outdoor"), default)).Names.SequenceEqual(["IMG_02"]), "Excel filters by sheet name");
        var commaExcel = CreateTestExcelFile("comma.xlsx", [("Sheet1", [["IMG_01, IMG_02, IMG_03"]])]);
        Check((await parser.ReadAsync(commaExcel, new ParseOptions(), default)).Names.Count == 3, "Excel cells with delimiter-separated names split properly");
        var emptyExcel = CreateTestExcelFile("empty.xlsx", [("Empty", [])]);
        Throws(() => excelParser.Read(emptyExcel, new ParseOptions()), "Empty Excel file rejected");
        var source = Path.Combine(_root, "source");
        var first = Write("source/IMG_01.JPG", "jpeg-original");
        Write("source/IMG_01.CR3", "raw-original");
        Write("source/Camera B/img_01.jpg", "other-camera");
        Write("source/Camera B/IMG_02.CR3");
        Write("source/unrelated.PNG");
        Write("source/Selected/IMG_03.JPG");
        var scan = Scan(source, ["img_01", "IMG_02", "IMG_03", "missing"], exclude: Path.Combine(source, "Selected"));
        Check(scan.Files.Count == 4 && scan.Missing.SequenceEqual(new[] { "IMG_03", "missing" }), "Recursive scan, multiple extensions, missing names, destination exclusion");
        Check(Scan(source, ["IMG_01", "IMG_02"], false).Files.Count == 2, "Nonrecursive scan excludes nested images");
        Check(Scan(source, ["IMG_01.JPG"], ignore: false).Files.Count == 2, "Exact-extension mode ignores RAW counterpart");
        Check(Scan(source, ["IMG_01"], ignore: false).Files.Count == 3, "Bare names match selected extensions in exact mode");
        Check(Scan(source, ["IMG_01", "IMG_01.JPG"], ignore: false).Files.Count == 3, "Overlapping requests never duplicate physical files");
        var output = Path.Combine(_root, "output");
        var copier = new FileCopyService();
        var copy = await copier.CopyAsync(scan, new(output, CollisionPolicy.Rename), null, default);
        Check(copy.Copied == 4 && copy.Errors.Count == 0 && File.Exists(Path.Combine(output, "IMG_01 (1).JPG")), "Rename policy preserves duplicate filenames from separate cameras");
        Check(File.ReadAllText(first) == "jpeg-original" && File.ReadAllText(Path.Combine(output, "IMG_01.JPG")) == "other-camera", "Original and copied contents verified");
        Check(!Directory.EnumerateFiles(output, "*.tmp").Any(), "No temporary files after successful copy");
        var skip = await copier.CopyAsync(scan, new(output, CollisionPolicy.Skip), null, default);
        Check(skip.Skipped == 4 && skip.Copied == 0, "Skip policy preserves existing files");
        var single = scan with { Files = scan.Files.Where(f => PathSafety.Equal(f.FullPath, first)).ToArray() };
        var replaced = await copier.CopyAsync(single, new(output, CollisionPolicy.Replace), null, default);
        Check(replaced.Copied == 1 && File.ReadAllText(Path.Combine(output, "IMG_01.JPG")) == "jpeg-original", "Replace commits new copy to existing destination");
        var replaceBatch = await copier.CopyAsync(scan, new(Path.Combine(_root, "replace-batch"), CollisionPolicy.Replace), null, default);
        Check(replaceBatch.Copied == 3 && replaceBatch.Errors.Count == 1, "Replace never overwrites another source's output within a batch");
        var self = await copier.CopyAsync(scan, new(Path.Combine(source, "Camera B"), CollisionPolicy.Replace), null, default);
        Check(self.Errors.Count == 3 && File.ReadAllText(Path.Combine(source, "Camera B/img_01.jpg")) == "other-camera", "Copy destination cannot overwrite any scanned original");
        File.AppendAllText(first, "-changed");
        var changed = await copier.CopyAsync(single, new(output, CollisionPolicy.Replace), null, default);
        Check(changed.Errors.Count == 1 && File.ReadAllText(Path.Combine(output, "IMG_01.JPG")) == "jpeg-original", "Source changed since scan is reported without replacing destination");
        var missingPath = Write("deleted/IMG_99.JPG");
        var deletedScan = Scan(Path.GetDirectoryName(missingPath)!, ["IMG_99"]); File.Delete(missingPath);
        var deleted = await copier.CopyAsync(deletedScan, new(output, CollisionPolicy.Rename), null, default);
        Check(deleted.Errors.Count == 1, "Deleted source becomes per-file error");
        using var cancel = new CancellationTokenSource();
        var cancelResult = await copier.CopyAsync(scan, new(Path.Combine(_root, "cancelled"), CollisionPolicy.Rename), new InlineProgress(_ => cancel.Cancel()), cancel.Token);
        Check(cancelResult.Cancelled && cancelResult.Copied == 0 && !Directory.EnumerateFiles(Path.Combine(_root, "cancelled")).Any(), "Cancellation cleans partial copy and preserves originals");
        var largeCopyPath = Write("byte-progress/large.jpg");
        File.WriteAllBytes(largeCopyPath, new byte[4 * 1024 * 1024]);
        var largeScan = Scan(Path.GetDirectoryName(largeCopyPath)!, ["large"]);
        var byteEvents = new List<OperationProgress>();
        var byteOutput = Path.Combine(_root, "byte-output");
        var byteCopy = await copier.CopyAsync(largeScan, new(byteOutput, CollisionPolicy.Rename), new InlineProgress(byteEvents.Add), default);
        Check(byteCopy.Copied == 1 && byteEvents.Any(p => p.Completed == 0 && p.ProcessedBytes > 0 && p.ProcessedBytes < p.TotalBytes), "Copy reports byte progress before a large file completes");
        Check(byteEvents[^1].ProcessedBytes == 4 * 1024 * 1024 && byteEvents[^1].TransferredBytes == 4 * 1024 * 1024 && byteEvents[^1].BytesPerSecond > 0 && byteEvents[^1].RemainingSeconds == 0, "Copy telemetry accounts for every byte with finite throughput and completed ETA");
        Check(byteEvents.Zip(byteEvents.Skip(1)).All(pair => pair.First.ProcessedBytes <= pair.Second.ProcessedBytes), "Byte progress is monotonic during a successful transfer");
        byteEvents.Clear();
        await copier.CopyAsync(largeScan, new(byteOutput, CollisionPolicy.Skip), new InlineProgress(byteEvents.Add), default);
        Check(byteEvents[^1].ProcessedBytes == byteEvents[^1].TotalBytes && byteEvents[^1].TransferredBytes == 0 && byteEvents[^1].RemainingSeconds == null, "Skipped files complete work without inventing transfer speed or ETA");
        using (var midFileCancel = new CancellationTokenSource())
        {
            var interruptedOutput = Path.Combine(_root, "mid-file-cancel");
            var interrupted = await copier.CopyAsync(largeScan, new(interruptedOutput, CollisionPolicy.Rename), new InlineProgress(p =>
            { if (p.TransferredBytes > 0) midFileCancel.Cancel(); }), midFileCancel.Token);
            Check(interrupted.Cancelled && interrupted.Copied == 0 && !Directory.EnumerateFiles(interruptedOutput).Any() && new FileInfo(largeCopyPath).Length == 4 * 1024 * 1024, "Cancelling inside a file removes its partial output and preserves the source");
        }
        var pauseControl = new CopyPauseToken();
        var pauseReached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var pausedOutput = Path.Combine(_root, "paused-copy");
        var pausedCopy = copier.CopyAsync(largeScan, new(pausedOutput, CollisionPolicy.Rename), new InlineProgress(p =>
        {
            if (p.TransferredBytes <= 0 || pauseControl.IsPaused) return;
            pauseControl.Pause(); pauseReached.TrySetResult();
        }), default, pauseControl);
        await pauseReached.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await Task.Delay(50);
        Check(!pausedCopy.IsCompleted && Directory.EnumerateFiles(pausedOutput, "*.tmp").Any(), "Pause holds an in-progress file at a safe temporary checkpoint");
        pauseControl.Resume();
        var resumedCopy = await pausedCopy;
        Check(resumedCopy.Copied == 1 && !Directory.EnumerateFiles(pausedOutput, "*.tmp").Any() && File.Exists(Path.Combine(pausedOutput, "large.jpg")), "Resume continues the same copy and commits the completed file once");
        var checkpointSource = Path.Combine(_root, "checkpoint-source"); Directory.CreateDirectory(checkpointSource);
        var checkpointA = Path.Combine(checkpointSource, "A.JPG"); var checkpointB = Path.Combine(checkpointSource, "B.JPG");
        File.WriteAllBytes(checkpointA, new byte[2 * 1024 * 1024]); File.WriteAllBytes(checkpointB, new byte[2 * 1024 * 1024]);
        var checkpointScan = Scan(checkpointSource, ["A", "B"]);
        var checkpointPause = new CopyPauseToken();
        var checkpointReached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var checkpointOutput = Path.Combine(_root, "checkpoint-output");
        var checkpointCopy = copier.CopyAsync(checkpointScan, new(checkpointOutput, CollisionPolicy.Rename), new InlineProgress(p =>
        {
            if (p.Completed != 1 || checkpointPause.IsPaused) return;
            checkpointPause.Pause(); checkpointReached.TrySetResult();
        }), default, checkpointPause);
        await checkpointReached.Task.WaitAsync(TimeSpan.FromSeconds(5));
        File.AppendAllText(checkpointB, "changed while paused");
        checkpointPause.Resume();
        var checkpointResult = await checkpointCopy;
        Check(checkpointResult.Copied == 1 && checkpointResult.Errors.Count == 1 && File.Exists(Path.Combine(checkpointOutput, "A.JPG")) && !File.Exists(Path.Combine(checkpointOutput, "B.JPG")), "Resume keeps completed checkpoints and revalidates each remaining source before copying");
        Throws(() => PathSafety.Destination(source, false, source, false, ""), "Output equal to source rejected");
        Throws(() => PathSafety.Destination(source, true, "", true, "../escape"), "Invalid output subfolder rejected");
        Throws(() => PathSafety.Destination(source, true, "", true, "CON"), "Windows reserved folder rejected");
        Check(PathSafety.Destination(source, true, "", false, "Selected") == Path.Combine(source, "Selected"), "Alongside mode always creates a subfolder");
        var list = Write("list.txt", "IMG_01,IMG_02,IMG_99");
        var dialogs = new FakeDialogs { ReportPath = Path.Combine(_root, "report.txt") };
        var vm = new MainViewModel(dialogs) { TxtPath = list, SourceFolder = source };
        Check(!vm.CopyCommand.CanExecute(null), "Copy disabled before scan");
        await vm.ScanAsync();
        Check(vm.MatchedCount == 5 && vm.MissingCount == 1 && vm.CopyCommand.CanExecute(null), "View model scan updates counts and enables Copy");
        vm.SpecificFolder = true; vm.OutputFolder = Path.Combine(_root, "vm-output"); vm.Subfolder = false;
        dialogs.Confirm = false;
        await vm.CopyAsync();
        Check(!Directory.Exists(vm.OutputFolder), "Cancelling confirmation creates no destination");
        dialogs.Confirm = true;
        await vm.CopyAsync();
        Check(vm.Status == "Copy complete" && Directory.GetFiles(vm.OutputFolder).Length == 5 && !vm.Busy, "View model confirmation and async copy complete successfully");
        vm.ExportCommand.Execute(null);
        Check(File.ReadAllText(dialogs.ReportPath).Contains("IMG_99"), "Export includes missing names");
        vm.SearchText = "camera b";
        Check(vm.VisibleFiles.Count == 3 && vm.MatchedCount == 5 && vm.CopyLabel.Contains("5"), "Search filters relative paths without changing the copy set");
        vm.SearchText = "img_99";
        Check(vm.VisibleFiles.Count == 0 && vm.VisibleMissing.Count == 1, "Search also filters missing names case-insensitively");
        vm.ClearSearchCommand.Execute(null);
        Check(vm.VisibleFiles.Count == 5, "Clearing search restores all results");
        vm.Alongside = true;
        Check(vm.UseSubfolder, "Alongside mode displays subfolder as enabled even after specific-folder mode disabled it");
        vm.SpecificFolder = true;
        var settingsPath = Path.Combine(_root, "preferences", "settings.json");
        var settings = new SettingsService(settingsPath);
        var remembered = new MainViewModel(dialogs, settings) { TxtPath = list, SourceFolder = source, SpecificFolder = true, OutputFolder = output, Subfolder = false, Policy = 2 };
        remembered.SelectJpgCommand.Execute(null);
        remembered.SaveSettings();
        var restored = new MainViewModel(dialogs, settings);
        Check(restored.TxtPath == list && restored.OutputFolder == output && restored.SpecificFolder && !restored.Subfolder && restored.Policy == 2 && restored.Extensions.Where(e => e.Selected).Select(e => e.Name).SequenceEqual(new[] { "JPG", "JPEG" }), "Preferences restore paths, collision policy, output mode and JPG preset");
        Check(!restored.CopyCommand.CanExecute(null), "Restored settings never restore stale scan results");
        File.WriteAllText(settingsPath, "invalid JSON");
        Check(new MainViewModel(dialogs, settings).Alongside, "Corrupted settings fall back to defaults");
        File.WriteAllText(settingsPath, "{\"Policy\":999,\"Extensions\":null,\"TxtPath\":null}");
        Check(new MainViewModel(dialogs, settings).Policy == 2, "Invalid saved preference values are normalized safely");
        Check(restored.ApplyDroppedPaths([list], "txt") && restored.ApplyDroppedPaths([source], "source"), "TXT and source folder drops are accepted");
        Check(!restored.ApplyDroppedPaths([first], "txt") && !restored.ApplyDroppedPaths([list], "source"), "Invalid drop types are rejected");
        Check(restored.ApplyDroppedPaths([tableExcel], "txt"), "Excel file drops are accepted");
        Check(restored.IsExcel && restored.SelectedExcelColumn?.Index == 1, "Excel drop activates Excel mode and auto-selects recommended column");
        var excelScanVm = new MainViewModel(dialogs) { TxtPath = tableExcel, SourceFolder = source };
        Check(excelScanVm.IsExcel && excelScanVm.SelectedExcelColumn?.Index == 1, "Excel list view model detects Excel and selects photo column");
        await excelScanVm.ScanAsync();
        Check(excelScanVm.MatchedCount == 5 && excelScanVm.MissingCount == 1, "Scan photos using Excel list matches source folder files");
        excelScanVm.ClearSession();
        Check(!excelScanVm.IsExcel && excelScanVm.TxtPath.Length == 0, "Clearing session resets Excel mode");
        Check(!excelScanVm.HasFileSelected && excelScanVm.FileFormatLabel == "", "Format label is empty when no file is selected");
        excelScanVm.TxtPath = list;
        Check(excelScanVm.HasFileSelected && !excelScanVm.IsExcel && excelScanVm.FileFormatLabel == "TXT", "TXT file shows TXT format label and badge");
        excelScanVm.TxtPath = tableExcel;
        Check(excelScanVm.HasFileSelected && excelScanVm.IsExcel && excelScanVm.FileFormatLabel == "EXCEL", "Excel file shows EXCEL format label and badge");
        Check(excelScanVm.BrowseTxtOnlyCommand.CanExecute(null) && excelScanVm.BrowseExcelCommand.CanExecute(null), "Quick Excel and TXT browse commands are available");
        Check(restored.ApplyDroppedPaths([output], "output") && restored.SpecificFolder && restored.OutputFolder == output, "Output folder drop selects specific destination mode");
        vm.SearchText = "nothing";
        vm.CopyMissingCommand.Execute(null);
        Check(dialogs.ClipboardText == "IMG_99", "Copy missing command copies every missing code regardless of search filter");
        vm.SearchText = "";
        vm.SelectedFile = vm.Files[0];
        vm.CopyPathCommand.Execute(null); vm.RevealFileCommand.Execute(null); vm.PreviewCommand.Execute(null);
        Check(dialogs.ClipboardText == vm.SelectedFile.FullPath && dialogs.RevealedPath == vm.SelectedFile.FullPath && dialogs.PreviewedPath == vm.SelectedFile.FullPath, "Row actions target the selected file");
        Check(dialogs.PreviewedList.SequenceEqual(vm.VisibleFiles), "TXT Quick Preview receives the current visible result order");
        vm.ToggleIncludedCommand.Execute(null);
        Check(vm.CopyCount == 4 && vm.MatchedCount == 5 && vm.CopyLabel.Contains("4"), "Exclusion updates copy count without changing scan totals");
        vm.OutputFolder = Path.Combine(_root, "subset-output");
        await vm.CopyAsync();
        Check(dialogs.ConfirmedCount == 4 && Directory.GetFiles(vm.OutputFolder).Length == 4, "Confirmation and copy use exactly the included subset");
        // Select a root JPG while excluding the camera JPG: the excluded original still must be protected.
        var protectionScan = Scan(source, ["IMG_01"]);
        var rootJpg = protectionScan.Files.Single(f => f.RelativePath == "IMG_01.JPG");
        var protectedResult = await copier.CopyAsync(protectionScan, new(Path.Combine(source, "Camera B"), CollisionPolicy.Replace, new HashSet<string> { rootJpg.FullPath }), null, default);
        Check(protectedResult.Errors.Count == 1 && File.ReadAllText(Path.Combine(source, "Camera B/img_01.jpg")) == "other-camera", "Excluded originals remain protected from overwrite during subset copy");
        foreach (var file in vm.Files) file.IncludeInCopy = false;
        Check(!vm.CopyCommand.CanExecute(null), "Copy is disabled when every file is excluded");
        vm.IncludeAllCommand.Execute(null);
        Check(vm.CopyCount == 5 && vm.FormatBreakdown.Contains("JPG") && vm.FormatBreakdown.Contains("CR3"), "Restore selection and format breakdown reflect scanned files");
        Check(dialogs.SoundCount >= 2, "Completed copies can notify with sound");
        var previewPath = Path.Combine(_root, "preview", "IMG_700.JPG"); Directory.CreateDirectory(Path.GetDirectoryName(previewPath)!);
        var pixels = Enumerable.Repeat((byte)140, 32 * 24 * 3).ToArray();
        var sample = BitmapSource.Create(32, 24, 96, 96, PixelFormats.Rgb24, null, pixels, 32 * 3);
        var jpeg = new JpegBitmapEncoder(); jpeg.Frames.Add(BitmapFrame.Create(sample));
        using (var stream = File.Create(previewPath)) jpeg.Save(stream);
        var previewService = new PreviewService();
        var jpegResult = await Task.Run(() => previewService.Load(previewPath, default));
        Check(jpegResult.Image is { IsFrozen: true }, "JPEG preview is decoded off-thread into an immutable image");
        using (var thumbVm = new ReviewViewModel(new FakeDialogs(), new ReviewCatalogService(Path.Combine(_root, "thumb-catalog.json")), new ReviewSessionService(Path.Combine(_root, "thumb-session.json"))))
        {
            var thumbDirectory = Path.Combine(_root, "thumbnail-demand"); Directory.CreateDirectory(thumbDirectory);
            for (var index = 0; index < 514; index++)
            {
                var path = Path.Combine(thumbDirectory, $"photo-{index}.jpg"); File.Copy(previewPath, path);
                var info = new FileInfo(path); thumbVm.Photos.Add(new(path, thumbDirectory, info.Length, info.LastWriteTimeUtc));
            }
            foreach (var photo in thumbVm.Photos) await thumbVm.RequestThumbnailAsync(photo);
            Check(thumbVm.Photos[^1].Thumbnail != null, "Viewport thumbnail requests load photos beyond the old first-120 limit");
            Check(thumbVm.Photos.Count(photo => photo.Thumbnail != null) == 512 && thumbVm.Photos[0].Thumbnail == null, "Thumbnail retention releases older images after 512 decoded tiles");
            await thumbVm.RequestThumbnailAsync(thumbVm.Photos[0]);
            Check(thumbVm.Photos[0].Thumbnail != null, "Returning to an evicted thumbnail reloads it on demand");
            thumbVm.CurrentPhoto = thumbVm.Photos[1];
            await WaitUntil(() => !thumbVm.IsPreviewLoading, "Loupe thumbnail retention");
            Check(thumbVm.Photos[1].Thumbnail != null && thumbVm.Photos.Count(p => p.Thumbnail != null) == 512,
                "Loupe-generated thumbnails share the grid retention budget");
            thumbVm.ThumbnailSize = 350;
            Check(new ReviewPreferencesService(Path.Combine(_root, "review-preferences.json")).Load().ThumbnailSize == 350, "Thumbnail size persists in review preferences");
        }
        var histogram = new HistogramService().Calculate(jpegResult.Image!, default);
        Check(histogram.Chart.IsFrozen && histogram.HighlightPercent == 0 && histogram.ShadowPercent == 0 && histogram.AverageLuminance is > 0.5 and < 0.6, "RGB histogram reports luminance and clipping from the decoded preview");
        var portraitPath = Path.Combine(_root, "preview", "portrait.jpg");
        var metadata = new BitmapMetadata("jpg"); metadata.SetQuery("/app1/ifd/{ushort=274}", (ushort)6);
        var portraitEncoder = new JpegBitmapEncoder(); portraitEncoder.Frames.Add(BitmapFrame.Create(sample, null, metadata, null));
        using (var stream = File.Create(portraitPath)) portraitEncoder.Save(stream);
        var portrait = previewService.Load(portraitPath, default);
        Check(portrait.Image is { PixelWidth: 24, PixelHeight: 32 }, "JPEG preview respects portrait EXIF orientation");
        var rawPreviewPath = Write("preview/IMG_700.CR3", "not-a-raw-decoder-fixture");
        var rawResult = await Task.Run(() => previewService.Load(rawPreviewPath, default));
        Check(rawResult.Image != null && rawResult.Description.Contains("matching JPG preview"), "Unsupported RAW uses an explicitly labelled matching JPG preview");
        Check(ReferenceEquals(jpegResult.Image, previewService.Load(previewPath, default).Image), "Repeated preview reuses the frozen cached bitmap");
        var beforeChange = rawResult.Image;
        File.SetLastWriteTimeUtc(previewPath, DateTime.UtcNow.AddMinutes(1));
        Check(!ReferenceEquals(beforeChange, previewService.Load(rawPreviewPath, default).Image), "Changing a companion JPG invalidates its RAW preview cache");
        var retainedPreview = previewService.Load(previewPath, default);
        previewService.ClearCache();
        Check(!ReferenceEquals(retainedPreview.Image, previewService.Load(previewPath, default).Image), "Release preview memory clears retained Loupe images");
        var evicting = new PreviewService(cacheCapacity: 1);
        var firstCached = evicting.Load(previewPath, default);
        evicting.Load(portraitPath, default);
        Check(!ReferenceEquals(firstCached.Image, evicting.Load(previewPath, default).Image), "LRU evicts previews when the entry limit is reached");
        var tinyCache = new PreviewService(cacheByteLimit: 1);
        Check(!ReferenceEquals(tinyCache.Load(previewPath, default).Image, tinyCache.Load(previewPath, default).Image), "Images above the byte budget are not retained");
        Check(!ReferenceEquals(previewService.Load(previewPath, default, 96).Image, previewService.Load(previewPath, default, 1400).Image), "Thumbnail quality cannot poison the Loupe cache");
        using (var cancelledPreview = new CancellationTokenSource())
        {
            cancelledPreview.Cancel();
            try { previewService.Load(previewPath, cancelledPreview.Token); throw new Exception("Cache ignored cancellation"); }
            catch (OperationCanceledException) { Check(true, "Cache hits respect cancellation"); }
        }
        var deletedCompanion = Write("companion-delete/photo.cr3", "unsupported");
        var companionJpg = Path.ChangeExtension(deletedCompanion, ".jpg");
        File.Copy(previewPath, companionJpg);
        Check(previewService.Load(deletedCompanion, default).Image != null, "Companion index finds an existing JPG");
        File.Delete(companionJpg);
        Check(previewService.Load(deletedCompanion, default).Image == null, "Deleted JPG cannot be returned from a stale preview cache");
        Check(previewService.Load(Path.Combine(_root, "missing.CR3"), default).Image == null, "Missing/unsupported preview reports unavailable without crashing");
        // A lossless, high-frequency fixture exposes accidental thumbnail upscaling and decode caps.
        const int detailWidth = 6000, detailHeight = 900;
        var detailPixels = new byte[detailWidth * detailHeight * 3];
        for (var i = 0; i < detailPixels.Length; i++) detailPixels[i] = (byte)(i % 251);
        var detailSource = BitmapSource.Create(detailWidth, detailHeight, 96, 96, PixelFormats.Bgr24, null, detailPixels, detailWidth * 3);
        var detailPath = Path.Combine(_root, "detail", "detail.png"); Directory.CreateDirectory(Path.GetDirectoryName(detailPath)!);
        var detailEncoder = new PngBitmapEncoder(); detailEncoder.Frames.Add(BitmapFrame.Create(detailSource));
        using (var stream = File.Create(detailPath)) detailEncoder.Save(stream);
        foreach (var edge in new[] { 3600, 4800 })
        {
            var highQuality = await Task.Run(() => previewService.Load(detailPath, default, edge));
            Check(highQuality.Image?.PixelWidth == edge && highQuality.Image.PixelHeight == edge * detailHeight / detailWidth, $"Preview decodes actual {edge}px detail beyond the old 2400px limit");
        }
        var originalDetail = await Task.Run(() => previewService.Load(detailPath, default, 0));
        Check(originalDetail.Image is { PixelWidth: detailWidth, PixelHeight: detailHeight, IsFrozen: true }, "Original preview retains the complete source resolution");
        var actualPixels = new byte[detailPixels.Length]; new FormatConvertedBitmap(originalDetail.Image!, PixelFormats.Bgr24, null, 0).CopyPixels(actualPixels, detailWidth * 3, 0);
        Check(actualPixels.SequenceEqual(detailPixels), "Original preview preserves every pixel of a lossless source without resampling");
        Check(previewService.Load(previewPath, default, 4800).Image?.PixelWidth == 32, "High preview quality does not enlarge a low-resolution source during decoding");
        Check(previewService.Load(portraitPath, default, 0).Image is { PixelWidth: 24, PixelHeight: 32 }, "Original quality preserves EXIF orientation");
        var detailHistogram = new HistogramService().Calculate(originalDetail.Image!, default);
        Check(detailHistogram.Chart.IsFrozen && detailHistogram.AverageLuminance is > 0 and < 1, "Full-resolution histogram works with bounded row buffers");
        using (var detailVm = new ReviewViewModel(new FakeDialogs(), new ReviewCatalogService(Path.Combine(_root, "detail-catalog.json")), new ReviewSessionService(Path.Combine(_root, "detail-session.json")), new ReviewPreferencesService(Path.Combine(_root, "detail-preferences.json"))))
        {
            detailVm.PreviewMaxEdge = 1800;
            await detailVm.ImportAsync(Path.GetDirectoryName(detailPath)!);
            await WaitUntil(() => !detailVm.IsPreviewLoading, "initial detail preview");
            Check(detailVm.PreviewImage?.PixelWidth == 1800, "Review initially respects its selected preview quality");
            detailVm.PreviewMaxEdge = 4800;
            await WaitUntil(() => !detailVm.IsPreviewLoading, "quality change");
            Check(detailVm.PreviewImage?.PixelWidth == 4800 && detailVm.CurrentPhoto?.Thumbnail?.PixelWidth <= 240, "Changing quality immediately reloads the current photo without retaining it as a catalog thumbnail");
            detailVm.ViewMode = 1; detailVm.ZoomTo(2, 100, 50);
            await WaitUntil(() => !detailVm.IsPreviewLoading, "original zoom preview");
            Check(detailVm.PreviewImage?.PixelWidth == detailWidth && detailVm.PanX == -100 && detailVm.PanY == -50, "Loupe zoom loads full-resolution detail and preserves the cursor anchor");
            detailVm.ResetZoom();
            await WaitUntil(() => !detailVm.IsPreviewLoading, "return to Fit");
            Check(detailVm.PreviewImage?.PixelWidth == 4800 && detailVm.ZoomLabel == "Fit", "Fit restores the chosen preview quality and is labelled accurately");
            detailVm.FullResolutionOnZoom = false; detailVm.ZoomTo(2, 0, 0);
            await WaitUntil(() => !detailVm.IsPreviewLoading, "fixed quality zoom");
            Check(detailVm.PreviewImage?.PixelWidth == 4800, "Full-resolution loading on zoom can be disabled");
            detailVm.PreviewMaxEdge = 0;
            await WaitUntil(() => !detailVm.IsPreviewLoading, "explicit Original quality");
            Check(detailVm.PreviewImage?.PixelWidth == detailWidth, "Explicit Original quality works independently of automatic zoom loading");
            detailVm.FilterIndex = 7;
            await detailVm.ImportAsync(Path.GetDirectoryName(detailPath)!);
            Check(detailVm.FilterIndex == 0 && detailVm.FilteredPhotos.Count == 1 && detailVm.CurrentPhoto != null, "A new folder import clears a stale color filter so imported photos are visible");
            detailVm.FilterIndex = 4;
            await detailVm.ImportPathsAsync([detailPath]);
            Check(detailVm.FilterIndex == 0 && detailVm.CurrentPhoto != null, "Dropped files also clear a stale rating filter");
            detailVm.PreviewMaxEdge = 1200; detailVm.PreviewMaxEdge = 0;
            await detailVm.ImportPathsAsync([previewPath]);
            await WaitUntil(() => !detailVm.IsPreviewLoading, "navigation during decoding");
            Check(detailVm.CurrentPhoto?.Name == "IMG_700.JPG" && detailVm.PreviewImage?.PixelWidth == 32, "A completed older decode cannot replace the current photo during rapid quality changes and navigation");
        }
        var savedDetailPreferences = new ReviewPreferencesService(Path.Combine(_root, "detail-preferences.json")).Load();
        Check(savedDetailPreferences.PreviewMaxEdge == 0 && !savedDetailPreferences.FullResolutionOnZoom, "Original quality and automatic zoom preference survive saving");
        var legacyPreferencesPath = Write("legacy-preview-preferences.json", "{\"PreviewMaxEdge\":1800}");
        using (var legacyVm = new ReviewViewModel(new FakeDialogs(), new ReviewCatalogService(Path.Combine(_root, "legacy-catalog.json")), new ReviewSessionService(Path.Combine(_root, "legacy-session.json")), new ReviewPreferencesService(legacyPreferencesPath)))
            Check(legacyVm.PreviewMaxEdge == 1800 && legacyVm.FullResolutionOnZoom && legacyVm.RawPreviewMode == 0, "Existing quality preferences are kept while enabling original resolution on zoom and fast embedded RAW mode");
        await TestRawPreviewOptimizationAsync();
        await TestInCameraRatingSelectionAsync();
        await TestClientReview(previewPath);
        await TestDelivery(previewPath);
        var reviewRoot = Path.Combine(_root, "review"); Directory.CreateDirectory(reviewRoot);
        File.Copy(previewPath, Path.Combine(reviewRoot, "IMG_10.JPG"));
        File.Copy(previewPath, Path.Combine(reviewRoot, "IMG_2.JPG"));
        File.Copy(previewPath, Path.Combine(reviewRoot, "IMG_1.JPG"));
        Write("review/notes.txt", "ignored");
        Directory.CreateDirectory(Path.Combine(reviewRoot, "nested")); File.Copy(previewPath, Path.Combine(reviewRoot, "nested", "IMG_3.JPG"));
        var imported = new ReviewImportService().Import(reviewRoot, true, null, default);
        Check(imported.Photos.Select(p => p.Name).Take(3).SequenceEqual(new[] { "IMG_1.JPG", "IMG_2.JPG", "IMG_10.JPG" }) && imported.Photos.Count == 4, "Review import supports nested images and natural filename ordering");
        Check(new ReviewImportService().Import(reviewRoot, false, null, default).Photos.Count == 3, "Review import can exclude subfolders");
        var droppedFiles = new ReviewImportService().ImportPaths([Path.Combine(reviewRoot, "IMG_10.JPG"), Path.Combine(reviewRoot, "IMG_2.JPG")], true, null, default);
        Check(droppedFiles.Photos.Select(p => p.Name).SequenceEqual(new[] { "IMG_2.JPG", "IMG_10.JPG" }), "Review accepts multiple dropped image files");
        var mixedDrop = new ReviewImportService().ImportPaths([reviewRoot, Path.Combine(reviewRoot, "IMG_2.JPG")], true, null, default);
        Check(mixedDrop.Photos.Count == 4, "Dropping a folder and one of its photos does not duplicate the image");
        var catalogPath = Path.Combine(_root, "review-catalog.json");
        var reviewDialogs = new FakeDialogs();
        reviewDialogs.ReviewSources = [reviewRoot];
        using (var pickerReview = new ReviewViewModel(reviewDialogs, new ReviewCatalogService(Path.Combine(_root, "picker-catalog.json")), new ReviewSessionService(Path.Combine(_root, "picker-session.json"))))
        {
            pickerReview.ImportCommand.Execute(null);
            var pickerDeadline = DateTime.UtcNow.AddSeconds(5);
            while ((pickerReview.Busy || pickerReview.Photos.Count == 0) && DateTime.UtcNow < pickerDeadline) await Task.Delay(20);
            Check(pickerReview.Photos.Count == 4 && pickerReview.Folder == Path.GetFullPath(reviewRoot), "The single import button imports the folder selected in the visual image browser");
        }
        var sessionPath = Path.Combine(_root, "review-session.json");
        using var reviewVm = new ReviewViewModel(reviewDialogs, new ReviewCatalogService(catalogPath), new ReviewSessionService(sessionPath));
        await reviewVm.ImportAsync(reviewRoot);
        reviewVm.CurrentPhoto = reviewVm.Photos.Single(p => p.Name == "IMG_2.JPG");
        reviewVm.SetRating(4); reviewVm.SetFlag(ReviewFlag.Pick); reviewVm.SetColor(ReviewColor.Red);
        Check(reviewVm.CurrentPhoto.Rating == 4 && reviewVm.PickCount == 1 && reviewVm.ColorCount == 1 && File.Exists(catalogPath), "Review shortcuts store rating, Pick and color label immediately");
        reviewVm.CopySourceFolder(); reviewVm.OpenSourceFolder();
        Check(reviewDialogs.ClipboardText == reviewRoot && reviewDialogs.OpenedFolder == reviewRoot, "Source folder actions copy and open the imported folder");
        var ratedBeforeHover = reviewVm.CurrentPhoto.Rating;
        reviewVm.PreviewRating(2);
        Check(reviewVm.DisplayRating == 2 && reviewVm.CurrentPhoto.Rating == ratedBeforeHover, "Hover previews the star count without changing the saved rating");
        reviewVm.PreviewRating(null);
        Check(reviewVm.DisplayRating == ratedBeforeHover, "Leaving the stars restores the actual rating display");
        reviewVm.SetColor(ReviewColor.Purple);
        Check(new ReviewCatalogService(catalogPath).Get(reviewVm.CurrentPhoto.FullPath)?.ColorLabel == ReviewColor.Purple && reviewVm.CurrentPhoto.ColorHex == "#AC78D1", "Purple label persists in the catalog with a distinct tile color");
        reviewVm.FilterIndex = 11;
        Check(reviewVm.FilteredPhotos.Count == 1 && reviewVm.CurrentPhoto.ColorLabel == ReviewColor.Purple, "Purple filter displays matching photos");
        reviewVm.FilterIndex = 0; reviewVm.Undo();
        Check(reviewVm.Photos.Single(p => p.Name == "IMG_2.JPG").ColorLabel == ReviewColor.Red, "Undo restores the color before Purple was applied");
        reviewVm.CurrentPhoto = reviewVm.Photos.Single(p => p.Name == "IMG_2.JPG");
        reviewVm.FilterIndex = 1;
        Check(reviewVm.FilteredPhotos.Count == 1 && reviewVm.FilteredPhotos[0].Name == "IMG_2.JPG", "Review filter shows Pick photos");
        reviewVm.FilterIndex = 3;
        Check(reviewVm.FilteredPhotos.Count == 1, "Review filter applies minimum star rating");
        reviewVm.FilterIndex = 7;
        Check(reviewVm.FilteredPhotos.Count == 1 && reviewVm.FilteredPhotos[0].ColorLabel == ReviewColor.Red, "Review filter selects a color label");
        Check(reviewVm.VisibleScopeSummary.Contains("1/4") && reviewVm.SendVisibleLabel.Contains("1") && reviewVm.CopyVisibleRatedLabel.Contains("1"), "Delivery actions state the visible filter scope and rated-photo count");
        reviewVm.FilterIndex = 5;
        Check(reviewVm.HasNoFilteredPhotos && reviewVm.FilteredPhotos.Count == 0, "An empty filter result exposes a recoverable empty state");
        reviewVm.ShowAllCommand.Execute(null);
        Check(reviewVm.FilterIndex == 0 && reviewVm.FilteredPhotos.Count == 4 && !reviewVm.HasNoFilteredPhotos, "Show all photos recovers from an empty filter without changing ratings");
        reviewVm.FilterIndex = 0; reviewVm.CurrentPhoto = reviewVm.FilteredPhotos[0]; reviewVm.MoveGrid(3);
        Check(reviewVm.CurrentPhoto == reviewVm.FilteredPhotos[3], "Grid up/down navigation moves by a complete thumbnail row");
        reviewVm.FilterIndex = 7;
        reviewVm.CopyNamesCommand.Execute(null);
        Check(reviewDialogs.ClipboardText == "IMG_2", "Review copies filtered photo names without extensions");
        var transferList = reviewVm.CreateTransferList(reviewVm.FilteredPhotos)!;
        Check(File.ReadAllLines(transferList).SequenceEqual(new[] { "IMG_2" }), "Review creates an extension-free TXT list that can drive RAW filtering");
        reviewDialogs.Confirm = true;
        var ratedExport = Path.Combine(_root, "rated-export");
        await reviewVm.ExportRatedAsync(ratedExport);
        Check(File.Exists(Path.Combine(ratedExport, "IMG_2.JPG")), "Review exports rated photos with the protected copy service");
        var fiveStar = reviewVm.Photos.Single(photo => photo.Name == "IMG_1.JPG");
        reviewVm.SetRating(fiveStar == null ? [] : [fiveStar], 5); reviewVm.FilterIndex = 4;
        var fiveStarExport = Path.Combine(_root, "five-star-export");
        await reviewVm.ExportRatedAsync(fiveStarExport);
        Check(File.Exists(Path.Combine(fiveStarExport, "IMG_1.JPG")) && !File.Exists(Path.Combine(fiveStarExport, "IMG_2.JPG")), "Rated export respects the active 5-star filter");
        var batchRated = reviewVm.Photos.Where(photo => photo.Name != "IMG_2.JPG").Take(2).ToArray();
        reviewVm.SetRating(batchRated, 3); reviewVm.SetColor(batchRated, ReviewColor.Blue);
        Check(batchRated.All(photo => photo.Rating == 3 && photo.ColorLabel == ReviewColor.Blue), "A multi-selection receives rating and color in one batch");
        reviewVm.SetColor(batchRated, ReviewColor.None);
        Check(batchRated.All(photo => photo.ColorLabel == ReviewColor.None), "The asterisk action can clear color labels from a multi-selection");
        Check(reviewVm.OverlayVisible && reviewVm.OverlayMessage.Contains("COLOR LABEL CLEARED"), "Review actions show immediate on-image feedback");
        reviewVm.Undo();
        Check(batchRated.All(photo => photo.ColorLabel == ReviewColor.Blue), "Undo restores a color change for the complete multi-selection");
        reviewVm.SetColor(batchRated, ReviewColor.None);
        var rotatedPhoto = reviewVm.Photos.Single(photo => photo.Name == "IMG_2.JPG");
        reviewVm.Rotate([rotatedPhoto], 90); reviewVm.Rotate([rotatedPhoto], -90); reviewVm.Rotate([rotatedPhoto], 90);
        Check(rotatedPhoto.Rotation == 90, "Review rotation normalizes left and right 90-degree turns");
        reviewVm.ResetZoom(); reviewVm.ZoomBy(1);
        Check(Math.Abs(reviewVm.Zoom - 1.25) < 0.001, "Loupe zoom increases in controlled steps");
        reviewVm.ResetZoom(); reviewVm.ZoomTo(2, 200, -100);
        Check(Math.Abs(reviewVm.PanX + 200) < 0.001 && Math.Abs(reviewVm.PanY - 100) < 0.001, "Cursor-centered zoom keeps the pointed image location under the pointer");
        reviewVm.PanTo(120, -80);
        Check(reviewVm.PanX == 120 && reviewVm.PanY == -80, "A zoomed Loupe image can be panned horizontally and vertically");
        reviewVm.ResetZoom();
        Check(Math.Abs(reviewVm.Zoom - 1) < 0.001 && reviewVm.PanX == 0 && reviewVm.PanY == 0, "Reset zoom returns to 100 percent and centers the image");
        var selectedExport = Path.Combine(_root, "selected-export");
        await reviewVm.ExportSelectedAsync(batchRated, selectedExport);
        Check(batchRated.All(photo => File.Exists(Path.Combine(selectedExport, photo.Name))), "Context export copies exactly the selected photo group");
        reviewVm.FilterIndex = 7; reviewVm.ViewMode = 1; reviewVm.CurrentPhoto = reviewVm.FilteredPhotos.Single(p => p.Name == "IMG_2.JPG");
        reviewVm.SaveSessionNow();
        using var restoredSession = new ReviewViewModel(reviewDialogs, new ReviewCatalogService(catalogPath), new ReviewSessionService(sessionPath));
        await restoredSession.RestoreSessionAsync();
        Check(restoredSession.Photos.Count == 4 && restoredSession.FilterIndex == 7 && restoredSession.ViewMode == 1 && restoredSession.CurrentPhoto?.Name == "IMG_2.JPG", "Review session restores imported sources, filter, view mode and current photo");
        var preferencesPath = Path.Combine(_root, "custom-review-preferences.json");
        using (var preferencesVm = new ReviewViewModel(reviewDialogs, new ReviewCatalogService(Path.Combine(_root, "preferences-catalog.json")), new ReviewSessionService(Path.Combine(_root, "preferences-session.json")), new ReviewPreferencesService(preferencesPath)))
        {
            preferencesVm.PreviewMaxEdge = 2400; preferencesVm.ZoomStepPercent = 50; preferencesVm.ClickZoomPercent = 300; preferencesVm.OverlayPosition = 1;
            preferencesVm.ShowFilmstrip = false; preferencesVm.FilmstripHeight = 200; preferencesVm.SaveFilmstripSize();
            preferencesVm.HelpShortcut = "Ctrl+H"; preferencesVm.ZenShortcut = "F"; preferencesVm.ResetZoomShortcut = "Ctrl+0";
        }
        using (var restoredPreferences = new ReviewViewModel(reviewDialogs, new ReviewCatalogService(Path.Combine(_root, "preferences-catalog-2.json")), new ReviewSessionService(Path.Combine(_root, "preferences-session-2.json")), new ReviewPreferencesService(preferencesPath)))
            Check(restoredPreferences.PreviewMaxEdge == 2400 && restoredPreferences.ZoomStepPercent == 50 && restoredPreferences.ClickZoomPercent == 300 && restoredPreferences.OverlayPosition == 1 && restoredPreferences.HelpShortcut == "Ctrl+H" && restoredPreferences.ZenShortcut == "F" && restoredPreferences.ResetZoomShortcut == "Ctrl+0", "Custom review display and shortcut preferences persist");
        using (var displayPreferences = new ReviewViewModel(reviewDialogs, new ReviewCatalogService(Path.Combine(_root, "display-catalog.json")), new ReviewSessionService(Path.Combine(_root, "display-session.json")), new ReviewPreferencesService(preferencesPath)))
        {
            Check(!displayPreferences.ShowFilmstrip && displayPreferences.FilmstripHeight == 200 && displayPreferences.FilmstripRowHeight == 0, "Filmstrip height and visibility survive preferences reload");
            displayPreferences.ShowFilmstrip = true; displayPreferences.FilmstripHeight = 900;
            Check(displayPreferences.FilmstripHeight == 260 && displayPreferences.FilmThumbHeight == 210, "Filmstrip resizing clamps its maximum and scales thumbnail geometry");
        }

        var clearSessionPath = Path.Combine(_root, "clear-session.json");
        var clearCatalogPath = Path.Combine(_root, "clear-catalog.json");
        var clearDialogs = new FakeDialogs { ConfirmClearSession = true };
        using (var clearReview = new ReviewViewModel(clearDialogs, new ReviewCatalogService(clearCatalogPath), new ReviewSessionService(clearSessionPath)))
        {
            await clearReview.ImportAsync(reviewRoot); clearReview.SetRating(3); clearReview.SaveSessionNow();
            clearReview.ClearSessionCommand.Execute(null);
            Check(clearReview.Photos.Count == 0 && !File.Exists(clearSessionPath) && File.Exists(clearCatalogPath), "Clearing the current session closes the catalog but preserves ratings metadata");
        }
        using var reopenedReview = new ReviewViewModel(reviewDialogs, new ReviewCatalogService(catalogPath), new ReviewSessionService(Path.Combine(_root, "reopened-session.json")));
        await reopenedReview.ImportAsync(reviewRoot);
        var persisted = reopenedReview.Photos.Single(p => p.Name == "IMG_2.JPG");
        Check(persisted.Rating == 4 && persisted.Flag == ReviewFlag.Pick && persisted.ColorLabel == ReviewColor.Red && persisted.Rotation == 90, "Ratings, flags, color labels and display rotation persist across review sessions");
        File.AppendAllText(persisted.FullPath, "changed");
        using var changedReview = new ReviewViewModel(reviewDialogs, new ReviewCatalogService(catalogPath), new ReviewSessionService(Path.Combine(_root, "changed-session.json")));
        await changedReview.ImportAsync(reviewRoot);
        Check(changedReview.Photos.Single(p => p.Name == "IMG_2.JPG").Rating == 0, "Changed image does not inherit a stale catalog rating");
        vm.DarkMode = true; vm.SaveSettings();
        Check(((SolidColorBrush)Application.Current.Resources["Surface"]).Color != Colors.White, "Dark mode changes application surface resources");
        vm.DarkMode = false;
        Check(Application.Current.Resources.Contains("AppBackground") && Application.Current.Resources.Contains("FieldBackground") && !Application.Current.Resources.Contains("CF3F5F3"), "Theme resources expose semantic names instead of encoded color values");
        var lightBackground = ((SolidColorBrush)Application.Current.Resources["AppBackground"]).Color;
        ThemeService.Apply(true);
        var darkBackground = ((SolidColorBrush)Application.Current.Resources["AppBackground"]).Color;
        Check(lightBackground != darkBackground && darkBackground == (Color)ColorConverter.ConvertFromString("#1B1B1B"), "Light and dark palettes explicitly define the application background token");
        ThemeService.Apply(false);
        var filterSettingsPath = Path.Combine(_root, "filter-session-settings.json");
        var guidedFilter = new MainViewModel(dialogs);
        Check(guidedFilter.WorkflowHint.StartsWith("Step 1/4"), "TXT Filter identifies the first required workflow step");
        guidedFilter.TxtPath = list;
        Check(guidedFilter.WorkflowHint.StartsWith("Step 2/4"), "TXT Filter advances its workflow hint after selecting a list");
        guidedFilter.SourceFolder = source;
        Check(guidedFilter.WorkflowHint.StartsWith("Step 3/4"), "TXT Filter advances its workflow hint after selecting a source folder");
        var filterSession = new MainViewModel(dialogs, new SettingsService(filterSettingsPath))
        {
            TxtPath = list,
            SourceFolder = source,
            OutputFolder = Path.Combine(_root, "old-output"),
            SearchText = "IMG"
        };
        filterSession.ClearSession();
        var clearedFilterSettings = new SettingsService(filterSettingsPath).Load();
        Check(filterSession.TxtPath.Length == 0 && filterSession.SourceFolder.Length == 0 && filterSession.OutputFolder.Length == 0 && filterSession.HasNoResults && clearedFilterSettings?.TxtPath.Length == 0 && clearedFilterSettings.SourceFolder.Length == 0, "Clearing the TXT Filter session removes saved paths and current results");
        var screenshot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../artifacts/screenshots"));
        Directory.CreateDirectory(screenshot);
        var window = new MainWindow { DataContext = vm, Width = 1240, Height = 1080 };
        Check(window.Icon != null && Application.GetResourceStream(new Uri("pack://application:,,,/PhotoFileFilter;component/Assets/qiqistudio_nobackground.png")) != null, "QiQi Studio icon and original logo are embedded resources");
        ((TxtFilterView)window.Content).ShowHelpPopup();
        Check(((FrameworkElement)((TxtFilterView)window.Content).FindName("FilterHelpOverlay")).Visibility == Visibility.Visible, "TXT Filter has its own in-window workflow guide");
        var filterGuideScan = (System.Windows.Controls.TextBlock)((TxtFilterView)window.Content).FindName("FilterGuideScanStep");
        var filterGuideScanText = string.Concat(filterGuideScan.Inlines.OfType<System.Windows.Documents.Run>().Select(run => run.Text));
        Check(filterGuideScanText.Contains("Quick Preview") && filterGuideScanText.Contains("Left/Right") && filterGuideScanText.Contains("R to rotate"), "TXT Filter guide documents Quick Preview navigation, zoom, pan and rotation");
        await Render(window, Path.Combine(screenshot, "filter-help.png"));
        ((TxtFilterView)window.Content).HideHelpPopup();
        await Render(window, Path.Combine(screenshot, "results.png"));
        window.Width = 1280; window.Height = 940;
        await Render(window, Path.Combine(screenshot, "default.png"));
        vm.DarkMode = true;
        await Render(window, Path.Combine(screenshot, "dark-results.png"));
        Check(((SolidColorBrush)((System.Windows.Controls.DataGrid)((TxtFilterView)window.Content).FindName("ResultsGrid")).RowBackground).Color == ((SolidColorBrush)Application.Current.Resources["Surface"]).Color, "Normal result rows use the dark surface as well as alternating rows");
        vm.DarkMode = false;
        ((FrameworkElement)((TxtFilterView)window.Content).FindName("OutputSettings")).BringIntoView();
        await Render(window, Path.Combine(screenshot, "output-settings.png"));
        vm.Comma = false;
        Check(vm.MatchedCount == 0 && !vm.CopyCommand.CanExecute(null), "Changing scan settings invalidates previous results");
        window.DataContext = new MainViewModel(dialogs);
        await Render(window, Path.Combine(screenshot, "empty.png"));
        window.Width = 1040; window.Height = 760;
        await Render(window, Path.Combine(screenshot, "compact.png"));
        window.Width = 960; window.Height = 620;
        await Render(window, Path.Combine(screenshot, "laptop.png"));
        ((MainViewModel)window.DataContext).DarkMode = true;
        await Render(window, Path.Combine(screenshot, "dark-laptop.png"));
        window.Width = 1280; window.Height = 940;
        await Render(window, Path.Combine(screenshot, "dark.png"));
        ThemeService.Apply(false);
        var previewInfo = new FileInfo(portraitPath);
        var previewWindow = new PreviewWindow(new PhotoFile(portraitPath, "portrait.jpg", "portrait.jpg", previewInfo.Length, previewInfo.LastWriteTimeUtc))
        { WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = -20000, ShowInTaskbar = false, ShowActivated = false };
        previewWindow.Show();
        var previewDeadline = DateTime.UtcNow.AddSeconds(5);
        while (((System.Windows.Controls.Image)previewWindow.FindName("PreviewImage")).Source == null && DateTime.UtcNow < previewDeadline) await Task.Delay(30);
        Check(((System.Windows.Controls.Image)previewWindow.FindName("PreviewImage")).Source != null, "Preview window loads and displays its image asynchronously");
        var nextPreviewInfo = new FileInfo(previewPath);
        var nextPreviewFile = new PhotoFile(previewPath, "IMG_700.JPG", "IMG_700.JPG", nextPreviewInfo.Length, nextPreviewInfo.LastWriteTimeUtc);
        var firstPreviewFile = previewWindow.CurrentFile;
        var originalPreviewBytes = File.ReadAllBytes(firstPreviewFile.FullPath);
        previewWindow.SetFiles(firstPreviewFile, [firstPreviewFile, nextPreviewFile]);
        previewWindow.Navigate(1);
        await WaitUntil(() => ((System.Windows.Controls.TextBlock)previewWindow.FindName("PreviewDescription")).Text.Contains("IMG_700.JPG"), "next quick preview");
        Check(previewWindow.CurrentFile == nextPreviewFile && ((System.Windows.Controls.TextBlock)previewWindow.FindName("PositionText")).Text == "2 / 2", "Quick Preview navigates the provided result list without reopening a window");
        previewWindow.ZoomBy(1); previewWindow.RotatePreview();
        Check(previewWindow.Zoom > 1 && previewWindow.Rotation == 90, "Quick Preview supports zoom and display rotation");
        Check(File.ReadAllBytes(firstPreviewFile.FullPath).SequenceEqual(originalPreviewBytes), "Quick Preview rotation does not modify original photo bytes");
        previewWindow.Navigate(-1);
        Check(previewWindow.Zoom == 1 && previewWindow.Rotation == 0, "Navigating Quick Preview resets the previous photo transforms");
        previewWindow.Navigate(1); previewWindow.Navigate(-1);
        await WaitUntil(() => ((System.Windows.Controls.TextBlock)previewWindow.FindName("PreviewDescription")).Text.Contains("portrait.jpg"), "latest quick preview decode");
        Check(((System.Windows.Controls.Image)previewWindow.FindName("PreviewImage")).Source is BitmapSource { PixelWidth: 24, PixelHeight: 32 }, "Quick Preview discards stale decodes after rapid navigation");
        await Render(previewWindow, Path.Combine(screenshot, "preview.png"));
        previewWindow.Width = 620; previewWindow.Height = 420;
        await Render(previewWindow, Path.Combine(screenshot, "preview-compact.png"));
        previewWindow.Navigate(1); previewWindow.Close();
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        var previousMainWindow = Application.Current.MainWindow;
        var previewHost = new Window { Width = 300, Height = 200, WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = -20000, ShowInTaskbar = false, ShowActivated = false };
        previewHost.Show(); Application.Current.MainWindow = previewHost;
        var realPreviewDialogs = new DialogService();
        realPreviewDialogs.ShowPreview(firstPreviewFile, [firstPreviewFile, nextPreviewFile]);
        var modelessPreview = Application.Current.Windows.OfType<PreviewWindow>().Single();
        Check(previewHost.IsEnabled && modelessPreview.IsVisible, "Quick Preview opens modelessly and keeps its owner enabled");
        realPreviewDialogs.ShowPreview(nextPreviewFile, [firstPreviewFile, nextPreviewFile]);
        Check(Application.Current.Windows.OfType<PreviewWindow>().Count() == 1 && modelessPreview.CurrentFile == nextPreviewFile, "Repeated preview actions reuse one window and refresh its result snapshot");
        modelessPreview.Close(); previewHost.Close(); Application.Current.MainWindow = previousMainWindow;
        reviewVm.FilterIndex = 0;
        reviewVm.ViewMode = 0;
        var reviewWindow = new ReviewWindow(reviewVm) { WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = -20000, Width = 1360, Height = 820, ShowInTaskbar = false, ShowActivated = false };
        Check(((System.Windows.Controls.ListBox)reviewWindow.FindName("GridPhotos")).SelectionMode == System.Windows.Controls.SelectionMode.Extended, "Grid supports Ctrl-click and Shift-click multi-selection");
        typeof(ReviewWindow).GetMethod("OnToggleZen", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.Invoke(reviewWindow, [reviewWindow, new RoutedEventArgs()]);
        Check(((System.Windows.Controls.ColumnDefinition)reviewWindow.FindName("NavigatorColumn")).Width.Value == 0 && ((System.Windows.Controls.ColumnDefinition)reviewWindow.FindName("RatingColumn")).Width.Value == 0, "Zen mode hides both review sidebars");
        typeof(ReviewWindow).GetMethod("OnToggleZen", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.Invoke(reviewWindow, [reviewWindow, new RoutedEventArgs()]);
        Check(((System.Windows.Controls.ColumnDefinition)reviewWindow.FindName("NavigatorColumn")).Width.Value > 0 && ((System.Windows.Controls.ColumnDefinition)reviewWindow.FindName("RatingColumn")).Width.Value > 0, "Zen mode restores both review sidebars");
        await CheckVirtualizedGrid(reviewWindow);
        reviewVm.ThumbnailSize = 260;
        Check(reviewVm.TileWidth == 272 && reviewVm.ThumbnailHeight == 206, "Thumbnail size updates both layout dimensions");
        await Render(reviewWindow, Path.Combine(screenshot, "review-grid-large.png"));
        reviewVm.ThumbnailSize = 166;
        await Render(reviewWindow, Path.Combine(screenshot, "review-grid.png"));
        var inspectorTabs = (System.Windows.Controls.TabControl)reviewWindow.FindName("InspectorTabs");
        var reviewSections = (System.Windows.Controls.StackPanel)reviewWindow.FindName("ReviewInspectorSections");
        Check(inspectorTabs.Items.Count == 2 && reviewSections.Children.Count == 4 && ((System.Windows.Controls.Expander)reviewSections.Children[0]).Header.ToString() == "Histogram", "Inspector combines Review and Deliver with Histogram first, alongside a separate Tools tab");
        var inspectorScroll = (System.Windows.Controls.ScrollViewer)reviewWindow.FindName("ReviewInspectorScroll");
        inspectorScroll.ScrollToEnd();
        await Render(reviewWindow, Path.Combine(screenshot, "review-deliver-tab.png"));
        inspectorScroll.ScrollToTop();
        inspectorTabs.SelectedIndex = 1;
        await Render(reviewWindow, Path.Combine(screenshot, "review-tools-tab.png"));
        inspectorTabs.SelectedIndex = 0;
        reviewVm.ShowFilmstrip = false;
        await Render(reviewWindow, Path.Combine(screenshot, "review-no-filmstrip.png"));
        Check(((System.Windows.Controls.RowDefinition)reviewWindow.FindName("FilmstripRow")).Height.Value == 0 && ((FrameworkElement)reviewWindow.FindName("FilmstripPanel")).Visibility == Visibility.Collapsed, "Hiding filmstrip returns its complete height to the workspace");
        reviewVm.ShowFilmstrip = true; reviewVm.FilmstripHeight = 210;
        await Render(reviewWindow, Path.Combine(screenshot, "review-tall-filmstrip.png"));
        reviewVm.FilmstripHeight = 124;
        reviewWindow.Width = 1080; reviewWindow.Height = 680;
        await Render(reviewWindow, Path.Combine(screenshot, "review-compact-inspector.png"));
        inspectorScroll.ScrollToEnd();
        await Render(reviewWindow, Path.Combine(screenshot, "review-compact-deliver.png"));
        inspectorScroll.ScrollToTop();
        inspectorTabs.SelectedIndex = 0; reviewWindow.Width = 1360; reviewWindow.Height = 820;

        reviewWindow.ShowHelpPopup();
        Check(((FrameworkElement)reviewWindow.FindName("HelpOverlay")).Visibility == Visibility.Visible, "F1 help is available as an in-window popup");
        var reviewGuideWorkflow = (System.Windows.Controls.TextBlock)reviewWindow.FindName("ReviewGuideWorkflow");
        var reviewGuideMouse = (System.Windows.Controls.TextBlock)reviewWindow.FindName("ReviewGuideMouse");
        Check(reviewGuideWorkflow.Text.Contains("press Space again") && reviewGuideWorkflow.Text.Contains("Ctrl+F") && reviewGuideWorkflow.Text.Contains("6–9 or T"), "Review guide documents Grid/Loupe toggle, Filmstrip and Purple label controls");
        Check(reviewGuideMouse.Text.Contains("press Space again to return to Grid"), "Mouse guide explains both directions of the Space toggle");
        await Render(reviewWindow, Path.Combine(screenshot, "review-help.png"));
        typeof(ReviewWindow).GetMethod("HideHelpPopup", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.Invoke(reviewWindow, null);
        typeof(ReviewWindow).GetMethod("OnShowSettings", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.Invoke(reviewWindow, [reviewWindow, new RoutedEventArgs()]);
        Check(((FrameworkElement)reviewWindow.FindName("SettingsOverlay")).Visibility == Visibility.Visible, "Review settings open as an in-window popup");
        var qualityCombo = (System.Windows.Controls.ComboBox)reviewWindow.FindName("PreviewQualityCombo");
        var previousQuality = reviewVm.PreviewMaxEdge;
        qualityCombo.SelectedValue = 0;
        Check(reviewVm.PreviewMaxEdge == 0 && qualityCombo.SelectedItem is PreviewQualityOption { MaxEdge: 0 }, "The quality selector applies Original to the review view model");
        qualityCombo.SelectedValue = previousQuality;
        var rawModeCombo = (System.Windows.Controls.ComboBox)reviewWindow.FindName("RawPreviewModeCombo");
        Check(rawModeCombo != null && rawModeCombo.Items.Count == 3 && reviewVm.RawPreviewMode == 0, "RAW preview mode selector exposes Fast, Smart, and Full modes defaulting to Fast embedded");
        rawModeCombo!.SelectedIndex = 1;
        Check(reviewVm.RawPreviewMode == 1, "RAW preview mode selector updates the review view model immediately");
        rawModeCombo.SelectedIndex = 0;
        await Render(reviewWindow, Path.Combine(screenshot, "review-settings.png"));
        typeof(ReviewWindow).GetMethod("HideSettingsPopup", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.Invoke(reviewWindow, null);
        reviewVm.ViewMode = 1;
        await Render(reviewWindow, Path.Combine(screenshot, "review-loupe.png"));
        using (var shortcutSource = new System.Windows.Interop.HwndSource(new System.Windows.Interop.HwndSourceParameters("Review shortcut test") { Width = 0, Height = 0, WindowStyle = 0 }))
        {
            var keyHandler = typeof(ReviewWindow).GetMethod("OnReviewKeyDown", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
            void Press(System.Windows.Input.Key key, object source)
            {
                var args = new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice, shortcutSource, 0, key)
                { RoutedEvent = System.Windows.Input.Keyboard.PreviewKeyDownEvent, Source = source };
                keyHandler.Invoke(reviewWindow, [reviewWindow, args]);
            }
            reviewVm.ViewMode = 0;
            var selectedBeforeSpace = reviewVm.CurrentPhoto;
            Press(System.Windows.Input.Key.Space, reviewWindow);
            Check(reviewVm.IsLoupe && reviewVm.CurrentPhoto == selectedBeforeSpace, "Space switches Grid to Loupe and preserves the selected photo");
            Press(System.Windows.Input.Key.Space, reviewWindow);
            Check(reviewVm.IsGrid && reviewVm.CurrentPhoto == selectedBeforeSpace, "Space switches Loupe back to Grid and preserves the selected photo");
            var searchPanel = (System.Windows.Controls.Expander)reviewWindow.FindName("FindPhotosPanel");
            searchPanel.IsExpanded = false;
            reviewWindow.ShowHelpPopup();
            ((System.Windows.Controls.Button)reviewWindow.FindName("GuideClient")).RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            Check(searchPanel.IsExpanded && ((FrameworkElement)reviewWindow.FindName("HelpOverlay")).Visibility == Visibility.Collapsed,
                "Client numbers action opens a collapsed search panel and exits the guide");
            Press(System.Windows.Input.Key.C, new System.Windows.Controls.TextBox());
            Check(reviewVm.IsGrid, "Typing C in the search field does not start Compare");
            Press(System.Windows.Input.Key.Space, new System.Windows.Controls.TextBox());
            Check(reviewVm.IsGrid, "Space remains available for typing in a Review text field");
            reviewVm.ViewMode = 2;
            Check(reviewVm.IsLoupe, "Legacy Compare mode normalizes to Loupe");
        }
        typeof(ReviewWindow).GetMethod("OnSendFilteredToFilter", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.Invoke(reviewWindow, [reviewWindow, new RoutedEventArgs()]);
        var embeddedFilter = (FrameworkElement)((System.Windows.Controls.ContentControl)reviewWindow.FindName("FilterHost")).Content;
        var embeddedVm = (MainViewModel)embeddedFilter.DataContext;
        Check(((FrameworkElement)reviewWindow.FindName("FilterHost")).Visibility == Visibility.Visible && ((FrameworkElement)reviewWindow.FindName("ReviewScreen")).Visibility == Visibility.Collapsed && reviewWindow.Title == $"QiQi Studio · Filter Photos by TXT List · v{typeof(ReviewWindow).Assembly.GetName().Version!.ToString(3)}", "TXT filter switches inside the same application window and retains the build version in its title");
        Check(File.Exists(embeddedVm.TxtPath) && embeddedVm.Extensions.Where(option => option.Selected).All(option => option.Name is "ARW" or "CR2" or "CR3" or "NEF" or "RAF" or "ORF" or "RW2" or "DNG"), "Sending review names fills the TXT input and selects the RAW preset");
        var embeddedFilterWindow = embeddedFilter as TxtFilterView ?? throw new Exception("TXT Filter must be a hosted UserControl.");
        Check(embeddedFilterWindow.InputBindings.Count == 3, "Hosted filter owns its scan, browse and cancel input bindings");
        embeddedFilterWindow.ShowHelpPopup();
        Check(((FrameworkElement)embeddedFilterWindow.FindName("FilterHelpOverlay")).Visibility == Visibility.Visible, "TXT Filter guide works inside the Review window");
        await Render(reviewWindow, Path.Combine(screenshot, "filter-help-embedded.png"));
        embeddedFilterWindow.HideHelpPopup();
        await Render(reviewWindow, Path.Combine(screenshot, "filter-embedded.png"));
        typeof(ReviewWindow).GetMethod("ShowReviewScreen", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.Invoke(reviewWindow, null);
        Check(((FrameworkElement)reviewWindow.FindName("ReviewScreen")).Visibility == Visibility.Visible && reviewWindow.Title == $"QiQi Studio · Import & Review · v{typeof(ReviewWindow).Assembly.GetName().Version!.ToString(3)}", "Review screen restores in the same window with its versioned title");
        LanguageService.UseForCurrentProcess(LanguageService.Vietnamese);
        Check(LanguageService.Text("Help") == "Hướng dẫn" && LanguageService.Text("Filter Photos by TXT List") == "Lọc ảnh theo danh sách TXT", "Vietnamese language catalog translates both workspaces");
        using var vietnameseVm = new ReviewViewModel(reviewDialogs, new ReviewCatalogService(Path.Combine(_root, "vi-catalog.json")), new ReviewSessionService(Path.Combine(_root, "vi-session.json")), new ReviewPreferencesService(Path.Combine(_root, "vi-preferences.json")));
        Check(vietnameseVm.Filters[0] == "Tất cả ảnh" && vietnameseVm.ExportPolicies[0].StartsWith("Tự đổi tên"), "Vietnamese view model options preserve stable filter indexes");
        var vietnameseReview = new ReviewWindow(vietnameseVm) { Width = 1360, Height = 820 };
        Check(((FrameworkElement)vietnameseReview.FindName("ReviewEmptyState")).Visibility == Visibility.Visible && vietnameseReview.Title == $"QiQi Studio · Nhập & Review · v{typeof(ReviewWindow).Assembly.GetName().Version!.ToString(3)}", "Review presents a localized starting action and versioned title before a folder is imported");
        var vietnameseReviewWorkflow = (System.Windows.Controls.TextBlock)vietnameseReview.FindName("ReviewGuideWorkflow");
        var vietnameseReviewWorkflowText = string.Concat(vietnameseReviewWorkflow.Inlines.OfType<System.Windows.Documents.Run>().Select(run => run.Text));
        Check(vietnameseReviewWorkflowText.Contains("nhấn Space lần nữa") && ((System.Windows.Controls.TextBlock)vietnameseReview.FindName("ReviewGuideMouse")).Text.Contains("về Grid"), "Vietnamese Review guide translates the current Grid/Loupe workflow");
        LanguageService.UseForCurrentProcess(LanguageService.English);
        vietnameseVm.RefreshLanguage();
        Check(((System.Windows.Controls.TextBlock)vietnameseReview.FindName("ReviewGuideMouse")).Text.Contains("return to Grid") && vietnameseVm.Filters[0] == "All Photos", "Open Review UI switches from Vietnamese to English without restart");
        LanguageService.UseForCurrentProcess(LanguageService.Vietnamese);
        vietnameseVm.RefreshLanguage();
        Check(((System.Windows.Controls.TextBlock)vietnameseReview.FindName("ReviewGuideMouse")).Text.Contains("về Grid") && vietnameseVm.Filters[0] == "Tất cả ảnh", "Open Review UI switches back to Vietnamese without restart");
        await Render(vietnameseReview, Path.Combine(screenshot, "vietnamese-review.png"));
        vietnameseReview.ShowHelpPopup();
        await Render(vietnameseReview, Path.Combine(screenshot, "vietnamese-review-help.png"));
        Check(((System.Windows.Controls.TextBlock)vietnameseReview.FindName("GuideCompareHint")).Text.Contains("2–4 ảnh") &&
              ((System.Windows.Controls.TextBlock)vietnameseReview.FindName("GuideJpegHint")).Text.Contains("Bàn giao"),
            "Vietnamese shortcut guide explains comparison selection and JPEG delivery");
        typeof(ReviewWindow).GetMethod("HideHelpPopup", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.Invoke(vietnameseReview, null);
        typeof(ReviewWindow).GetMethod("OnShowSettings", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.Invoke(vietnameseReview, [vietnameseReview, new RoutedEventArgs()]);
        await Render(vietnameseReview, Path.Combine(screenshot, "vietnamese-settings.png"));
        var vietnameseFilter = new MainWindow { DataContext = new MainViewModel(dialogs), Width = 1280, Height = 940 };
        var vietnameseFilterGuide = (System.Windows.Controls.TextBlock)((TxtFilterView)vietnameseFilter.Content).FindName("FilterGuideScanStep");
        var vietnameseFilterGuideText = string.Concat(vietnameseFilterGuide.Inlines.OfType<System.Windows.Documents.Run>().Select(run => run.Text));
        Check(vietnameseFilterGuideText.Contains("Xem nhanh"), "Vietnamese TXT guide translates Quick Preview instructions");
        await Render(vietnameseFilter, Path.Combine(screenshot, "vietnamese-filter.png"));
        ((TxtFilterView)vietnameseFilter.Content).ShowHelpPopup();
        await Render(vietnameseFilter, Path.Combine(screenshot, "vietnamese-filter-help.png"));
        var languageChooser = new LanguageWindow { Width = 560, Height = 390 };
        await Render(languageChooser, Path.Combine(screenshot, "language-first-run.png"));
        LanguageService.UseForCurrentProcess(LanguageService.English);
        Check(dialogs.Errors.Count == 0, "No unexpected UI errors during full workflow");
        Console.WriteLine($"\n{_passed} checks passed. Fixtures: {_root}\nScreenshots: {screenshot}");
        // Keep fixtures for manual reproduction; they contain generated text, never user photos.
    }
    private static T? FindVisual<T>(DependencyObject root) where T : DependencyObject
    {
        if (root is T match) return match;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            if (FindVisual<T>(VisualTreeHelper.GetChild(root, i)) is { } child) return child;
        return null;
    }
    private static async Task CheckVirtualizedGrid(ReviewWindow workspace)
    {
        var items = new System.Collections.ObjectModel.ObservableCollection<string>(Enumerable.Range(0, 8000).Select(i => $"Photo {i:0000}"));
        var factory = new FrameworkElementFactory(typeof(VirtualizingPhotoPanel));
        var list = new System.Windows.Controls.ListBox
        {
            ItemsSource = items, Width = 800, Height = 500,
            SelectionMode = System.Windows.Controls.SelectionMode.Extended,
            ItemsPanel = new System.Windows.Controls.ItemsPanelTemplate(factory),
            Style = (Style)workspace.FindResource("ReviewListBox")
        };
        System.Windows.Controls.ScrollViewer.SetCanContentScroll(list, true);
        System.Windows.Controls.ScrollViewer.SetHorizontalScrollBarVisibility(list, System.Windows.Controls.ScrollBarVisibility.Disabled);
        void Layout() { list.Measure(new Size(800, 500)); list.Arrange(new Rect(0, 0, 800, 500)); list.UpdateLayout(); }
        Layout();
        var panel = FindVisual<VirtualizingPhotoPanel>(list)!;
        Check(panel != null && panel.RealizedCount is > 0 and < 60 && panel.ScrollOwner != null, "8,000-item grid realizes only visible rows and connects pixel scrolling");
        list.SelectedItems.Add(items[1]); list.SelectedItems.Add(items[4]);
        panel!.SetVerticalOffset(double.PositiveInfinity); Layout();
        Check(list.ItemContainerGenerator.ContainerFromIndex(7999) != null && list.ItemContainerGenerator.ContainerFromIndex(0) == null && panel.RealizedCount < 60, "Scrolling to the end realizes the last photo and releases first-row containers");
        Check(list.SelectedItems.Count == 2, "Virtualized scrolling preserves multi-selection outside the viewport");
        list.ScrollIntoView(items[4000]);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle); Layout();
        Check(list.ItemContainerGenerator.ContainerFromIndex(4000) != null, "ScrollIntoView realizes an off-screen selected photo");
        panel.ItemWidth = 312; panel.ItemHeight = 250; Layout();
        Check(panel.Columns == 2 && panel.RealizedCount < 20, "Resizing thumbnail cells recalculates columns without realizing the catalog");
        items.Clear(); items.Add("Only photo"); Layout();
        Check(panel.VerticalOffset == 0 && panel.RealizedCount == 1, "Filtering down to one photo clamps stale scroll offsets and clears containers");
        items.Insert(0, "Inserted"); Layout(); items.RemoveAt(1); Layout();
        Check(panel.RealizedCount == 1 && list.ItemContainerGenerator.ContainerFromIndex(0) is System.Windows.Controls.ListBoxItem { Content: "Inserted" }, "Collection insertion and removal keep generated containers aligned");
    }
    private static async Task Render(Window window, string path)
    {
        var content = (FrameworkElement)window.Content;
        content.DataContext = window.DataContext;
        content.SetValue(System.Windows.Documents.TextElement.FontFamilyProperty, window.FontFamily);
        content.SetValue(System.Windows.Documents.TextElement.FontSizeProperty, window.FontSize);
        content.SetValue(System.Windows.Documents.TextElement.ForegroundProperty, window.Foreground);
        window.Content = null;
        content.Measure(new Size(window.Width, window.Height));
        content.Arrange(new Rect(0, 0, window.Width, window.Height)); content.UpdateLayout();
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        content.UpdateLayout();
        if (window is MainWindow)
        {
        var copyAction = (System.Windows.Controls.Button)((TxtFilterView)content).FindName("CopyAction");
        var point = copyAction.TransformToAncestor(content).Transform(new Point());
        Check(point.Y >= 0 && point.Y + copyAction.ActualHeight <= content.ActualHeight && point.X + copyAction.ActualWidth <= content.ActualWidth, "Copy button stays inside viewport: " + Path.GetFileName(path));
        var ancestor = VisualTreeHelper.GetParent(copyAction);
        while (ancestor != null && ancestor != content)
        {
            if (ancestor is System.Windows.Controls.ScrollViewer) throw new Exception("Copy button must not be in a scrolling container.");
            ancestor = VisualTreeHelper.GetParent(ancestor);
        }
        }
        var bitmap = new RenderTargetBitmap((int)window.Width, (int)window.Height, 96, 96, PixelFormats.Pbgra32);
        var background = new DrawingVisual();
        using (var drawing = background.RenderOpen()) drawing.DrawRectangle(window.Background, null, new Rect(0, 0, window.Width, window.Height));
        bitmap.Render(background);
        bitmap.Render(content);
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(path); encoder.Save(stream);
        window.Content = content;
        Check(stream.Length > 10000, "WPF layout rendered: " + Path.GetFileName(path));
    }
    private static async Task WaitUntil(Func<bool> ready, string operation)
    {
        var deadline = DateTime.UtcNow.AddSeconds(15);
        while (!ready() && DateTime.UtcNow < deadline) await Task.Delay(20);
        if (!ready()) throw new Exception("Timed out waiting for " + operation);
    }

    private static async Task TestInCameraRatingSelectionAsync()
    {
        var rateDir = Path.Combine(_root, "in-camera-ratings");
        Directory.CreateDirectory(rateDir);
        var baseJpeg = EncodeSyntheticJpeg(400, 300);

        // 1. JPEG with XMP xmp:Rating (element form = 4)
        var jpgXmpElem = Path.Combine(rateDir, "IMG_0001.JPG");
        File.WriteAllBytes(jpgXmpElem, InjectJpegApp1Xmp(baseJpeg, "<x:xmpmeta xmlns:x=\"adobe:ns:meta/\"><rdf:RDF xmlns:rdf=\"http://www.w3.org/1999/02/22-rdf-syntax-ns#\"><rdf:Description xmlns:xmp=\"http://ns.adobe.com/xap/1.0/\"><xmp:Rating>4</xmp:Rating></rdf:Description></rdf:RDF></x:xmpmeta>"));
        Check(PhotoRatingReader.ReadRating(jpgXmpElem) == 4, "PhotoRatingReader reads XMP element rating from JPEG");

        // 2. JPEG with XMP xap:Rating (attribute form = 5)
        var jpgXmpAttr = Path.Combine(rateDir, "IMG_0002.JPG");
        File.WriteAllBytes(jpgXmpAttr, InjectJpegApp1Xmp(baseJpeg, "<x:xmpmeta xmlns:x=\"adobe:ns:meta/\"><rdf:RDF xmlns:rdf=\"http://www.w3.org/1999/02/22-rdf-syntax-ns#\"><rdf:Description xmlns:xap=\"http://ns.adobe.com/xap/1.0/\" xap:Rating=\"5\"/></rdf:RDF></x:xmpmeta>"));
        Check(PhotoRatingReader.ReadRating(jpgXmpAttr) == 5, "PhotoRatingReader reads XMP attribute rating from JPEG");

        // 3. JPEG with EXIF IFD0 0x4746 Rating (3) and 0x4749 RatingPercent (75 -> 4)
        var jpgExif = Path.Combine(rateDir, "IMG_0003.JPG");
        File.WriteAllBytes(jpgExif, InjectJpegApp1ExifTiff(baseJpeg, BuildSimpleTiffWithTag(0x4746, 3, 1, 3)));
        Check(PhotoRatingReader.ReadRating(jpgExif) == 3, "PhotoRatingReader reads EXIF IFD0 0x4746 Rating from JPEG");

        var jpgPercent = Path.Combine(rateDir, "IMG_0004.JPG");
        File.WriteAllBytes(jpgPercent, InjectJpegApp1ExifTiff(baseJpeg, BuildSimpleTiffWithTag(0x4749, 3, 1, 75)));
        Check(PhotoRatingReader.ReadRating(jpgPercent) == 4, "PhotoRatingReader maps EXIF 0x4749 RatingPercent 75 to 4 stars");

        // 4. Canon CR3 with top-level XMP UUID box (rating 2)
        var cr3Rated = Path.Combine(rateDir, "IMG_0005.CR3");
        var baseCr3 = BuildCr3Fixture(baseJpeg, baseJpeg, EncodeSyntheticJpeg(160, 120), orientation: 1, useCo64: true);
        byte[] xmpUuid = [0xBE, 0x7A, 0xCF, 0xCB, 0x97, 0xA9, 0x42, 0xE8, 0x9C, 0x71, 0x99, 0x94, 0x91, 0xE3, 0xAF, 0xAC];
        var xmpPacket = System.Text.Encoding.UTF8.GetBytes("<?xpacket begin=\"\" id=\"W5M0MpCehiHzreSzNTczkc9d\"?><x:xmpmeta xmlns:x=\"adobe:ns:meta/\"><rdf:RDF xmlns:rdf=\"http://www.w3.org/1999/02/22-rdf-syntax-ns#\"><rdf:Description xmlns:xmp=\"http://ns.adobe.com/xap/1.0/\" xmp:Rating=\"2\"/></rdf:RDF></x:xmpmeta>");
        File.WriteAllBytes(cr3Rated, ConcatBytes(baseCr3, BuildIsoBox("uuid", ConcatBytes(xmpUuid, xmpPacket))));
        Check(PhotoRatingReader.ReadRating(cr3Rated) == 2, "PhotoRatingReader reads XMP UUID box rating from Canon CR3");

        // 5. Sony ARW with Sony MakerNote tag 0x2002 (rating 5)
        var arwRated = Path.Combine(rateDir, "IMG_0006.ARW");
        File.WriteAllBytes(arwRated, BuildSonyMakerNoteTiff(rating: 5));
        Check(PhotoRatingReader.ReadRating(arwRated) == 5, "PhotoRatingReader reads Sony MakerNote 0x2002 rating from ARW");

        // 6. Fujifilm RAF with embedded JPEG carrying Fujifilm MakerNote tag 0x1431 (rating 4)
        var rafRated = Path.Combine(rateDir, "IMG_0007.RAF");
        var fujiMakerTiff = BuildFujiMakerNoteTiff(rating: 4);
        File.WriteAllBytes(rafRated, BuildRafFixture(InjectJpegApp1ExifTiff(baseJpeg, fujiMakerTiff)));
        Check(PhotoRatingReader.ReadRating(rafRated) == 4, "PhotoRatingReader reads Fujifilm MakerNote 0x1431 rating from RAF");

        // 7. PNG with iTXt XMP rating (3)
        var pngRated = Path.Combine(rateDir, "IMG_0008.PNG");
        File.WriteAllBytes(pngRated, BuildPngWithXmp(3));
        Check(PhotoRatingReader.ReadRating(pngRated) == 3, "PhotoRatingReader reads iTXt XMP rating from PNG");

        // 8. Unrated RAW + XMP sidecar (.xmp)
        var unratedCr3 = Path.Combine(rateDir, "IMG_0009.CR3");
        File.WriteAllBytes(unratedCr3, baseCr3);
        Check(PhotoRatingReader.ReadRating(unratedCr3) == 0, "Unrated CR3 returns 0 rating");
        File.WriteAllText(Path.Combine(rateDir, "IMG_0009.xmp"), "<x:xmpmeta xmlns:x=\"adobe:ns:meta/\"><rdf:RDF xmlns:rdf=\"http://www.w3.org/1999/02/22-rdf-syntax-ns#\"><rdf:Description xmlns:xmp=\"http://ns.adobe.com/xap/1.0/\" xmp:Rating=\"4\"/></rdf:RDF></x:xmpmeta>");
        Check(PhotoRatingReader.ReadRating(unratedCr3) == 4, "PhotoRatingReader reads .xmp sidecar rating for RAW file");

        // 9. Rejected (-1) XMP returns 0 stars
        var jpgRejected = Path.Combine(rateDir, "IMG_0010.JPG");
        File.WriteAllBytes(jpgRejected, InjectJpegApp1Xmp(baseJpeg, "<x:xmpmeta xmlns:x=\"adobe:ns:meta/\"><rdf:RDF xmlns:rdf=\"http://www.w3.org/1999/02/22-rdf-syntax-ns#\"><rdf:Description xmlns:xmp=\"http://ns.adobe.com/xap/1.0/\" xmp:Rating=\"-1\"/></rdf:RDF></x:xmpmeta>"));
        Check(PhotoRatingReader.ReadRating(jpgRejected) == 0, "Rejected (-1) XMP rating maps to 0 stars");

        // 10. RatedPhotoScannerService with RAW+JPG pair matching
        var shootDir = Path.Combine(rateDir, "shoot");
        var jpgSub = Path.Combine(shootDir, "JPG");
        var rawSub = Path.Combine(shootDir, "RAW");
        Directory.CreateDirectory(jpgSub);
        Directory.CreateDirectory(rawSub);
        // Pair A: JPG rated 4★, CR3 unrated -> pair matching should pick CR3 with rating 4
        File.Copy(jpgXmpElem, Path.Combine(jpgSub, "DSC_1001.JPG"));
        File.WriteAllBytes(Path.Combine(rawSub, "DSC_1001.CR3"), baseCr3);
        // Pair B: JPG unrated, CR3 unrated -> excluded
        File.WriteAllBytes(Path.Combine(jpgSub, "DSC_1002.JPG"), baseJpeg);
        File.WriteAllBytes(Path.Combine(rawSub, "DSC_1002.CR3"), baseCr3);
        // Pair C: CR3 directly rated 2★
        File.Copy(cr3Rated, Path.Combine(rawSub, "DSC_1003.CR3"));

        var ratedScanner = new RatedPhotoScannerService();
        var pairScan = ratedScanner.Scan(new(shootDir, ["CR3"], MinimumRating: 1, Recursive: true, MatchSameNamePairs: true), null, default);
        Check(pairScan.Files.Count == 2 && pairScan.Files.Any(f => f.Name == "DSC_1001.CR3" && f.Rating == 4) && pairScan.Files.Any(f => f.Name == "DSC_1003.CR3" && f.Rating == 2),
            "RatedPhotoScannerService matches unrated RAW counterpart of a rated JPG and preserves rating");

        var strictScan = ratedScanner.Scan(new(shootDir, ["CR3"], MinimumRating: 3, Recursive: true, MatchSameNamePairs: false), null, default);
        Check(strictScan.Files.Count == 0, "RatedPhotoScannerService respects minimum star threshold and disables pair matching when unchecked");

        // 11. ReviewViewModel auto-loads in-camera ratings & preserves explicit clear across re-import
        var reviewCat = Path.Combine(rateDir, "review-cat.json");
        var reviewSess = Path.Combine(rateDir, "review-sess.json");
        var reviewDialogs = new FakeDialogs();
        using (var reviewVm = new ReviewViewModel(reviewDialogs, new ReviewCatalogService(reviewCat), new ReviewSessionService(reviewSess)))
        {
            await reviewVm.ImportAsync(shootDir);
            Check(reviewVm.RatedCount == 2 && reviewVm.Status.Contains("rated in camera"), "ReviewViewModel auto-populates in-camera ratings on import");
            reviewVm.FilterIndex = 12; // Camera Rated
            Check(reviewVm.FilteredPhotos.Count == 2, "Review Camera Rated filter isolates photos rated in-camera");
            var clearedTarget = reviewVm.Photos.Single(p => p.Name == "DSC_1001.JPG");
            reviewVm.SetRating([clearedTarget], 0);
        }
        using (var reopened = new ReviewViewModel(reviewDialogs, new ReviewCatalogService(reviewCat), new ReviewSessionService(reviewSess)))
        {
            await reopened.ImportAsync(shootDir);
            Check(reopened.Photos.Single(p => p.Name == "DSC_1001.JPG").Rating == 0 && reopened.Photos.Single(p => p.Name == "DSC_1001.JPG").CameraRating == 4,
                "Clearing an in-camera rating in Review persists across re-import without reverting");
        }

        // 12. MainViewModel In-Camera Rating mode scan, copy, settings persistence, and Send-to-TXT auto-switch
        var filterDialogs = new FakeDialogs { Confirm = true };
        var filterSettingsPath = Path.Combine(rateDir, "rating-filter-settings.json");
        var filterVm = new MainViewModel(filterDialogs, new SettingsService(filterSettingsPath));
        filterVm.UseRatingModeCommand.Execute(null);
        filterVm.SourceFolder = shootDir;
        filterVm.SelectRawCommand.Execute(null);
        filterVm.MinimumRating = 3;
        await filterVm.ScanAsync();
        Check(filterVm.IsRatingFilterMode && filterVm.MatchedCount == 1 && filterVm.Files[0].Name == "DSC_1001.CR3" && filterVm.HasRatedResults && filterVm.Files[0].StarsDisplay == "★★★★☆",
            "Filter workspace In-Camera Rating mode scans rated RAW pairs and displays star ratings");

        var copyDest = Path.Combine(rateDir, "copied-rated");
        filterVm.SpecificFolder = true;
        filterVm.OutputFolder = copyDest;
        filterVm.UseSubfolder = false;
        await filterVm.CopyAsync();
        Check(File.Exists(Path.Combine(copyDest, "DSC_1001.CR3")) && !File.Exists(Path.Combine(copyDest, "DSC_1002.CR3")),
            "Filter workspace In-Camera Rating mode copies only camera-rated photos");

        var reloadedFilterVm = new MainViewModel(filterDialogs, new SettingsService(filterSettingsPath));
        Check(reloadedFilterVm.IsRatingFilterMode && reloadedFilterVm.MinimumRating == 3 && reloadedFilterVm.MatchSameNamePairs,
            "In-Camera Rating mode settings persist across sessions");

        var screenshot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../artifacts/screenshots"));
        var ratingWindow = new MainWindow { DataContext = filterVm, Width = 1280, Height = 940 };
        await Render(ratingWindow, Path.Combine(screenshot, "rating-filter-mode.png"));
        LanguageService.UseForCurrentProcess(LanguageService.Vietnamese);
        filterVm.RefreshLanguage();
        var minRatingCombo = (System.Windows.Controls.ComboBox)((TxtFilterView)ratingWindow.Content).FindName("MinimumRatingCombo");
        Check(filterVm.RequestedCountLabel == "Ảnh đã Rate" && filterVm.RatingFilterOptions[0].Label.Contains("Tất cả ảnh đã Rate") && filterVm.MinimumRating == 3 && minRatingCombo.SelectedIndex == 2 && minRatingCombo.SelectedValue is int selStars && selStars == 3,
            "Vietnamese localization updates In-Camera Rating filter labels and preserves selected star threshold");
        await Render(ratingWindow, Path.Combine(screenshot, "vietnamese-rating-filter.png"));
        LanguageService.UseForCurrentProcess(LanguageService.English);

        var listFile = Path.Combine(rateDir, "transfer.txt");
        File.WriteAllText(listFile, "DSC_1002");
        filterVm.TxtPath = listFile;
        Check(filterVm.IsListFilterMode && !filterVm.IsRatingFilterMode, "Setting TxtPath automatically switches back from Rating mode to TXT/Excel mode");

        filterVm.UseRatingModeCommand.Execute(null);
        filterVm.ClearSession();
        Check(!filterVm.IsRatingFilterMode && filterVm.MinimumRating == 1 && filterVm.MatchSameNamePairs, "ClearSession resets In-Camera Rating mode defaults");
    }

    private static byte[] InjectJpegApp1Xmp(byte[] jpeg, string xmpXml)
    {
        var header = System.Text.Encoding.ASCII.GetBytes("http://ns.adobe.com/xap/1.0/\0");
        var body = System.Text.Encoding.UTF8.GetBytes(xmpXml);
        var payloadLen = header.Length + body.Length;
        var seg = new byte[4 + payloadLen];
        seg[0] = 0xFF; seg[1] = 0xE1;
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16BigEndian(seg.AsSpan(2, 2), (ushort)(payloadLen + 2));
        header.CopyTo(seg, 4);
        body.CopyTo(seg, 4 + header.Length);
        return ConcatBytes(jpeg[..2], seg, jpeg[2..]);
    }

    private static byte[] InjectJpegApp1ExifTiff(byte[] jpeg, byte[] tiff)
    {
        var header = System.Text.Encoding.ASCII.GetBytes("Exif\0\0");
        var payloadLen = header.Length + tiff.Length;
        var seg = new byte[4 + payloadLen];
        seg[0] = 0xFF; seg[1] = 0xE1;
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16BigEndian(seg.AsSpan(2, 2), (ushort)(payloadLen + 2));
        header.CopyTo(seg, 4);
        tiff.CopyTo(seg, 4 + header.Length);
        return ConcatBytes(jpeg[..2], seg, jpeg[2..]);
    }

    private static byte[] BuildSimpleTiffWithTag(ushort tag, ushort type, uint count, uint value)
    {
        var result = new byte[8 + 2 + 12 + 4];
        result[0] = (byte)'I'; result[1] = (byte)'I';
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(2, 2), 42);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(4, 4), 8);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(8, 2), 1);
        WriteTiffEntry(result.AsSpan(10, 12), tag, type, count, value);
        return result;
    }

    private static byte[] BuildSonyMakerNoteTiff(uint rating)
    {
        // Header(8) | IFD0(1 entry: 0x8769 ExifIFD) | ExifIFD(1 entry: 0x927C MakerNote) | MakerNote("SONY DSC \0\0\0" + 1 entry 0x2002)
        const int ifd0Off = 8;
        const int exifOff = ifd0Off + 2 + 12 + 4;
        const int makerOff = exifOff + 2 + 12 + 4;
        const int makerIfdOff = makerOff + 12;
        var total = makerIfdOff + 2 + 12 + 4;
        var result = new byte[total];
        result[0] = (byte)'I'; result[1] = (byte)'I';
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(2, 2), 42);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(4, 4), ifd0Off);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(ifd0Off, 2), 1);
        WriteTiffEntry(result.AsSpan(ifd0Off + 2, 12), 0x8769, 4, 1, exifOff);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(exifOff, 2), 1);
        WriteTiffEntry(result.AsSpan(exifOff + 2, 12), 0x927C, 7, (uint)(total - makerOff), makerOff);
        System.Text.Encoding.ASCII.GetBytes("SONY DSC ", result.AsSpan(makerOff, 9));
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(makerIfdOff, 2), 1);
        WriteTiffEntry(result.AsSpan(makerIfdOff + 2, 12), 0x2002, 4, 1, rating);
        return result;
    }

    private static byte[] BuildFujiMakerNoteTiff(uint rating)
    {
        const int ifd0Off = 8;
        const int exifOff = ifd0Off + 2 + 12 + 4;
        const int makerOff = exifOff + 2 + 12 + 4;
        const int makerIfdOff = makerOff + 12;
        var total = makerIfdOff + 2 + 12 + 4;
        var result = new byte[total];
        result[0] = (byte)'I'; result[1] = (byte)'I';
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(2, 2), 42);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(4, 4), ifd0Off);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(ifd0Off, 2), 1);
        WriteTiffEntry(result.AsSpan(ifd0Off + 2, 12), 0x8769, 4, 1, exifOff);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(exifOff, 2), 1);
        WriteTiffEntry(result.AsSpan(exifOff + 2, 12), 0x927C, 7, (uint)(total - makerOff), makerOff);
        System.Text.Encoding.ASCII.GetBytes("FUJIFILM", result.AsSpan(makerOff, 8));
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(makerOff + 8, 4), 12);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(makerIfdOff, 2), 1);
        WriteTiffEntry(result.AsSpan(makerIfdOff + 2, 12), 0x1431, 4, 1, rating);
        return result;
    }

    private static byte[] BuildPngWithXmp(int rating)
    {
        byte[] sig = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
        var keyword = System.Text.Encoding.ASCII.GetBytes("XML:com.adobe.adobe.xmp\0");
        var xmp = System.Text.Encoding.UTF8.GetBytes($"<x:xmpmeta xmlns:x=\"adobe:ns:meta/\"><rdf:RDF xmlns:rdf=\"http://www.w3.org/1999/02/22-rdf-syntax-ns#\"><rdf:Description xmlns:xmp=\"http://ns.adobe.com/xap/1.0/\" xmp:Rating=\"{rating}\"/></rdf:RDF></x:xmpmeta>");
        var payload = ConcatBytes(keyword, [0, 0, 0, 0], xmp);
        var chunk = new byte[12 + payload.Length];
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(chunk.AsSpan(0, 4), (uint)payload.Length);
        System.Text.Encoding.ASCII.GetBytes("iTXt", chunk.AsSpan(4, 4));
        payload.CopyTo(chunk, 8);
        var iend = new byte[12];
        System.Text.Encoding.ASCII.GetBytes("IEND", iend.AsSpan(4, 4));
        return ConcatBytes(sig, chunk, iend);
    }

    private static async Task TestDelivery(string sample)
    {
        var dest = Path.Combine(_root, "delivery");
        var file = new FileInfo(sample);
        var shot = new DeliveryPhoto(sample, file.Length, file.LastWriteTimeUtc, 90);
        var before = File.ReadAllBytes(sample);
        var result = await Task.Run(() => JpegDeliveryService.Export([shot, shot, shot with { Size = 0 }], dest, 16, 90, null, default));
        var outputs = Directory.GetFiles(dest);
        Check(result.Copied == 2 && result.Errors.Count == 1 && outputs.Length == 2 && File.ReadAllBytes(sample).SequenceEqual(before),
            "JPEG delivery preserves originals, resolves collisions and rejects changed inputs");
        using var input = File.OpenRead(outputs[0]);
        var frame = BitmapFrame.Create(input);
        Check(frame.PixelWidth == 12 && frame.PixelHeight == 16, "JPEG output respects rotation and long edge");
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();
        Check(JpegDeliveryService.Export([shot], dest, 16, 90, null, cancel.Token).Cancelled && Directory.GetFiles(dest).Length == 2,
            "Cancel JPEG export leaves no partial output");
        var photo = new ReviewPhoto(sample, file.DirectoryName!, file.Length, file.LastWriteTimeUtc);
        var compare = new CompareWindow([photo, photo, photo, photo]) { ShowInTaskbar = false, ShowActivated = false, Left = -20000, Top = -20000, WindowStartupLocation = WindowStartupLocation.Manual };
        compare.Show();
        var panes = (System.Windows.Controls.Primitives.UniformGrid)compare.FindName("Panes");
        var surfaces = panes.Children.Cast<System.Windows.Controls.DockPanel>().Select(p => ((System.Windows.Controls.Grid)p.Children[2]).Children[0]).ToArray();
        await WaitUntil(() => surfaces.All(p => FindVisual<System.Windows.Controls.Image>(p)?.Source != null), "compare decodes");
        Check(surfaces.Length == 4 && surfaces.All(p => ReferenceEquals(p.RenderTransform, surfaces[0].RenderTransform)), "All four compare views share one zoom and pan transform");
        compare.Close();
    }

    private static async Task TestClientReview(string sample)
    {
        Check(CustomerNumbers.TryParse("0012,12;24\n30–32", out var numbers) && numbers.SetEquals([12, 24, 30, 31, 32]),
            "Client ranges deduplicate padded numbers");
        Check(!CustomerNumbers.TryParse("42-1", out _) && !CustomerNumbers.TryParse("1-2000000000", out _)
            && !CustomerNumbers.TryParse("1,abc", out _) && CustomerNumbers.Suffix("ABC_12_edit.jpg") == null,
            "Invalid or excessive ranges fail closed, only final digits count");
        var dialog = new FakeDialogs { Confirm = true };
        using var vm = new ReviewViewModel(dialog, new(Path.Combine(_root,"client.json")), new(Path.Combine(_root,"client-session.json")), new(Path.Combine(_root,"client-prefs.json")));
        var root = Path.Combine(_root, "client");
        Write("client/A/IMG_0012.CR3");
        Write("client/B/IMG_0012.NEF");
        Write("client/A/IMG_0112.NEF");
        File.Copy(sample, Path.Combine(root, "A/IMG_0012.jpg"));
        File.Copy(sample, Path.Combine(root, "A/IMG_0031.jpg"));
        await vm.ImportAsync(root);
        vm.NumberInput = "12,30-32";
        vm.CopyMissing();
        Check(vm.FilteredPhotos.Count == 4 && dialog.ClipboardText == "30, 32", "Number lookup across folders and missing list");
        vm.FileKind = 1;
        var pair = vm.FilteredPhotos.Single(p => p.Partner != null);
        Check(pair.IsJpeg && pair.Partner?.Extension == "CR3" && vm.FilteredPhotos.Count == 3, "Group RAW with JPEG only in same folder");
        vm.SetRating([pair], 4);
        Check(pair.Partner?.Rating == 4 && vm.RatedCount == 2, "Both members rated");
        var output = Path.Combine(_root, "pair-copy");
        await vm.ExportSelectedAsync([pair], output);
        Check(Directory.GetFiles(output).Length == 2, "Copy both files in a group");
        vm.Undo();
        Check(vm.RatedCount == 0, "Undo applies to both files");
        vm.SearchText = "img_00";
        vm.FileKind = 2;
        Check(vm.FilteredPhotos.Count == 2 && pair.Partner == null, "RAW, name and number filters compose");
        vm.NumberInput = "invalid";
        Check(vm.HasNoFilteredPhotos, "Invalid input does not accidentally select all");
        vm.ShowAllCommand.Execute(null);
        Check(vm.FilteredPhotos.Count == 5, "Clear restores all formats and names");
    }

    private static async Task TestRawPreviewOptimizationAsync()
    {
        var rawDir = Path.Combine(_root, "raw-fast-preview");
        Directory.CreateDirectory(rawDir);

        var thumbJpeg = EncodeSyntheticJpeg(160, 120);
        var prvwJpeg = EncodeSyntheticJpeg(900, 600);
        var fullJpeg = EncodeSyntheticJpeg(1800, 1200);
        var preRotatedPortraitJpeg = EncodeSyntheticJpeg(600, 900);

        // 1. Canon EOS R6 CR3 (co64 + CMT1 portrait orientation 6 + THMB + top-level PRVW + full-res mdat JPEG + CRX track)
        var cr3Co64Path = Path.Combine(rawDir, "R6_PORTRAIT.CR3");
        File.WriteAllBytes(cr3Co64Path, BuildCr3Fixture(fullJpeg, prvwJpeg, thumbJpeg, orientation: 6, useCo64: true));
        using (var fs = File.OpenRead(cr3Co64Path))
        {
            var index = RawPreviewExtractor.Extract(fs);
            Check(index.Previews.Count == 3 && index.ContainerOrientation == 6, "Canon CR3 extractor finds THMB, PRVW, and full-res mdat JPEG while reading CMT1 orientation and skipping CRX sensor track");
            var thumbChoice = RawPreviewExtractor.SelectBestPreview(index, 240);
            var fastLoupeChoice = RawPreviewExtractor.SelectBestPreview(index, 800, 480);
            var fullLoupeChoice = RawPreviewExtractor.SelectBestPreview(index, 1800, 480);
            Check(thumbChoice?.SourceTag == "CR3-PRVW" && fastLoupeChoice?.SourceTag == "CR3-PRVW" && fullLoupeChoice?.SourceTag == "CR3-JPEG",
                "Canon CR3 preview selection uses lightweight PRVW for thumbnails/fast view and full-res mdat JPEG for high-detail Loupe");
        }

        var fastService = new PreviewService();
        var cr3Thumb = fastService.Load(cr3Co64Path, default, 240, RawPreviewMode.FastEmbedded);
        Check(cr3Thumb.Image is { PixelWidth: 160, PixelHeight: 240, IsFrozen: true }, "Canon CR3 Grid thumbnail decodes embedded PRVW with portrait CMT1 orientation without Windows RAW codec");
        var cr3Loupe = fastService.Load(cr3Co64Path, default, 2400, RawPreviewMode.FastEmbedded);
        Check(cr3Loupe.Image is { PixelWidth: 1200, PixelHeight: 1800, IsFrozen: true } && cr3Loupe.Description.Contains("Embedded RAW preview"),
            "Canon CR3 Loupe decodes full-res embedded JPEG with portrait orientation directly");
        Check(fastService.TryGetCached(cr3Co64Path, 2400, RawPreviewMode.FastEmbedded, false, out var cachedCr3) && ReferenceEquals(cachedCr3.Image, cr3Loupe.Image),
            "PreviewService exposes zero-wait cached hits for previously loaded or prefetched CR3 images");

        // Canon CR3 with 32-bit stco and pre-rotated portrait guard (must not rotate twice).
        var cr3StcoPath = Path.Combine(rawDir, "R6_STCO_PREROT.CR3");
        File.WriteAllBytes(cr3StcoPath, BuildCr3Fixture(preRotatedPortraitJpeg, preRotatedPortraitJpeg, thumbJpeg, orientation: 6, useCo64: false));
        var cr3StcoLoaded = fastService.Load(cr3StcoPath, default, 2400, RawPreviewMode.FastEmbedded);
        Check(cr3StcoLoaded.Image is { PixelWidth: 600, PixelHeight: 900 }, "Canon CR3 supports 32-bit stco and guards against double-rotating already portrait embedded JPEGs");

        // 2. Canon CR2 (IFD0 full-res single-strip JPEG + IFD1 thumbnail + IFD2 lossless SOF3 RAW strip that must be ignored)
        var cr2Path = Path.Combine(rawDir, "CANON_5D.CR2");
        File.WriteAllBytes(cr2Path, BuildCr2Fixture(fullJpeg, thumbJpeg, orientation: 1));
        var cr2Loaded = fastService.Load(cr2Path, default, 2400, RawPreviewMode.FastEmbedded);
        Check(cr2Loaded.Image is { PixelWidth: 1800, PixelHeight: 1200 } && cr2Loaded.Description.Contains("Embedded RAW preview"),
            "Canon CR2 extracts IFD0 single-strip full-res JPEG while rejecting lossless SOF3 RAW strips");

        // 3. Nikon NEF / DNG SubIFD array (CFA RAW + medium + full-res JPEGs)
        var nefPath = Path.Combine(rawDir, "NIKON_Z8.NEF");
        File.WriteAllBytes(nefPath, BuildTiffSubIfdRawFixture(prvwJpeg, fullJpeg, orientation: 1));
        var nefThumb = fastService.Load(nefPath, default, 240, RawPreviewMode.FastEmbedded);
        var nefLoupe = fastService.Load(nefPath, default, 2400, RawPreviewMode.FastEmbedded);
        Check(nefThumb.Image is { PixelWidth: 240, PixelHeight: 160 } && nefLoupe.Image is { PixelWidth: 1800, PixelHeight: 1200 },
            "Nikon NEF / TIFF SubIFD extractor extracts medium preview for Grid and full-res preview for Loupe");

        // 4. Sony ARW (small embedded preview alone vs upgraded by full-res companion JPG when RAW+JPG exists)
        var arwSoloDir = Path.Combine(rawDir, "arw-solo");
        Directory.CreateDirectory(arwSoloDir);
        var arwSoloPath = Path.Combine(arwSoloDir, "SONY_A7.ARW");
        File.WriteAllBytes(arwSoloPath, BuildArwFixture(EncodeSyntheticJpeg(800, 534), orientation: 1));
        var arwSoloLoaded = fastService.Load(arwSoloPath, default, 2400, RawPreviewMode.FastEmbedded);
        Check(arwSoloLoaded.Image is { PixelWidth: 800, PixelHeight: 534 } && arwSoloLoaded.Description.Contains("Embedded RAW preview"),
            "Sony ARW without companion JPG decodes its embedded JPEG preview directly");

        var arwPairDir = Path.Combine(rawDir, "arw-pair");
        Directory.CreateDirectory(arwPairDir);
        var arwPairPath = Path.Combine(arwPairDir, "SONY_PAIR.ARW");
        var arwCompanionPath = Path.Combine(arwPairDir, "SONY_PAIR.JPG");
        File.WriteAllBytes(arwPairPath, BuildArwFixture(EncodeSyntheticJpeg(800, 534), orientation: 1));
        File.WriteAllBytes(arwCompanionPath, fullJpeg);
        var arwPairLoaded = fastService.Load(arwPairPath, default, 2400, RawPreviewMode.FastEmbedded);
        Check(arwPairLoaded.Image is { PixelWidth: 1800, PixelHeight: 1200 } && arwPairLoaded.Description.Contains("matching JPG preview"),
            "Sony RAW+JPG automatically prefers the higher-resolution matching JPG over a smaller embedded ARW preview");

        // 5. Fujifilm RAF (offset 84/88 + embedded JPEG EXIF orientation 8)
        var rafPath = Path.Combine(rawDir, "FUJI_XT5.RAF");
        File.WriteAllBytes(rafPath, BuildRafFixture(EncodeSyntheticJpeg(900, 600, orientation: 8)));
        var rafLoaded = fastService.Load(rafPath, default, 2400, RawPreviewMode.FastEmbedded);
        Check(rafLoaded.Image is { PixelWidth: 600, PixelHeight: 900 }, "Fujifilm RAF extracts embedded JPEG from header offset 84 and respects its EXIF orientation");

        // 6. Panasonic RW2 (II U magic 0x0055 + tag 0x002E)
        var rw2Path = Path.Combine(rawDir, "LUMIX_S5.RW2");
        File.WriteAllBytes(rw2Path, BuildRw2Fixture(prvwJpeg, orientation: 1));
        var rw2Loaded = fastService.Load(rw2Path, default, 2400, RawPreviewMode.FastEmbedded);
        Check(rw2Loaded.Image is { PixelWidth: 900, PixelHeight: 600 }, "Panasonic RW2 extracts JpgFromRaw (tag 0x002E) from TIFF 0x0055 container");

        // 7. Olympus ORF (IIRO magic + ExifIFD MakerNote OLYMPUS\0II + 0x2020 CameraSettings + 0x0101/0x0102)
        var orfPath = Path.Combine(rawDir, "OM1.ORF");
        File.WriteAllBytes(orfPath, BuildOrfFixture(prvwJpeg, orientation: 1));
        var orfLoaded = fastService.Load(orfPath, default, 2400, RawPreviewMode.FastEmbedded);
        Check(orfLoaded.Image is { PixelWidth: 900, PixelHeight: 600 }, "Olympus ORF extracts embedded preview via MakerNote CameraSettings");

        // 8. Truncated/malformed CR3 must fail safely without throwing
        var corruptCr3 = Path.Combine(rawDir, "CORRUPT.CR3");
        File.WriteAllBytes(corruptCr3, [0, 0, 0, 24, (byte)'f', (byte)'t', (byte)'y', (byte)'p', (byte)'c', (byte)'r', (byte)'x', (byte)' ', 0, 0, 0, 1, 0, 0, 0, 99, (byte)'m', (byte)'o', (byte)'o', (byte)'v']);
        Check(fastService.Load(corruptCr3, default, 2400, RawPreviewMode.FastEmbedded).Image == null, "Malformed or truncated CR3 files fail safely without crashing");

        // 9. Loupe prefetch + RawPreviewMode persistence in ReviewViewModel with a Canon R6 CR3 folder
        var prefetchDir = Path.Combine(rawDir, "cr3-prefetch");
        Directory.CreateDirectory(prefetchDir);
        for (var i = 1; i <= 4; i++)
            File.WriteAllBytes(Path.Combine(prefetchDir, $"IMG_000{i}.CR3"), BuildCr3Fixture(fullJpeg, prvwJpeg, thumbJpeg, orientation: 1, useCo64: true));
        var prefetchPrefsPath = Path.Combine(rawDir, "prefetch-prefs.json");
        using (var vm = new ReviewViewModel(new FakeDialogs(), new ReviewCatalogService(Path.Combine(rawDir, "prefetch-cat.json")), new ReviewSessionService(Path.Combine(rawDir, "prefetch-sess.json")), new ReviewPreferencesService(prefetchPrefsPath)))
        {
            vm.HistogramEnabled = false;
            vm.ViewMode = 1;
            await vm.ImportAsync(prefetchDir);
            await WaitUntil(() => !vm.IsPreviewLoading && vm.PreviewImage != null, "initial CR3 Loupe load");
            Check(vm.PreviewImage is { PixelWidth: 1800, PixelHeight: 1200 }, "Review Loupe loads Canon CR3 embedded preview cleanly");
            // Give the 40ms debounced background prefetch time to warm IMG_0002.CR3.
            await Task.Delay(250);
            vm.Next();
            Check(vm.CurrentPhoto?.Name == "IMG_0002.CR3" && vm.PreviewImage is { PixelWidth: 1800, PixelHeight: 1200 } && !vm.IsPreviewLoading,
                "Loupe background prefetch makes advancing to the next Canon CR3 instantaneous via the cache-hit fast path");
            vm.RawPreviewMode = 1;
            Check(new ReviewPreferencesService(prefetchPrefsPath).Load().RawPreviewMode == 1, "RAW preview mode persists in review preferences");
        }
    }

    private static byte[] EncodeSyntheticJpeg(int width, int height, ushort orientation = 1)
    {
        var pixels = new byte[width * height * 3];
        for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
            {
                var idx = (y * width + x) * 3;
                pixels[idx] = (byte)(60 + (x * 160 / Math.Max(1, width)));
                pixels[idx + 1] = (byte)(80 + (y * 140 / Math.Max(1, height)));
                pixels[idx + 2] = 150;
            }
        var source = BitmapSource.Create(width, height, 96, 96, PixelFormats.Rgb24, null, pixels, width * 3);
        BitmapMetadata? metadata = null;
        if (orientation != 1)
        {
            metadata = new BitmapMetadata("jpg");
            metadata.SetQuery("/app1/ifd/{ushort=274}", orientation);
        }
        var encoder = new JpegBitmapEncoder { QualityLevel = 85 };
        encoder.Frames.Add(BitmapFrame.Create(source, null, metadata, null));
        using var ms = new MemoryStream();
        encoder.Save(ms);
        return ms.ToArray();
    }

    private static byte[] BuildIsoBox(string fourCC, byte[] payload)
    {
        var result = new byte[8 + payload.Length];
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(result.AsSpan(0, 4), (uint)result.Length);
        System.Text.Encoding.ASCII.GetBytes(fourCC, result.AsSpan(4, 4));
        payload.CopyTo(result, 8);
        return result;
    }

    private static byte[] ConcatBytes(params byte[][] parts)
    {
        var total = parts.Sum(p => p.Length);
        var result = new byte[total];
        var offset = 0;
        foreach (var part in parts)
        {
            part.CopyTo(result, offset);
            offset += part.Length;
        }
        return result;
    }

    private static byte[] BuildCr3Fixture(byte[] fullJpeg, byte[] prvwJpeg, byte[] thmbJpeg, ushort orientation, bool useCo64)
    {
        var ftyp = BuildIsoBox("ftyp", ConcatBytes(System.Text.Encoding.ASCII.GetBytes("crx "), [0, 0, 0, 1], System.Text.Encoding.ASCII.GetBytes("crx isom")));

        // CMT1 TIFF IFD0 with Orientation tag 0x0112
        var cmt1Tiff = new byte[26];
        cmt1Tiff[0] = (byte)'I'; cmt1Tiff[1] = (byte)'I';
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(cmt1Tiff.AsSpan(2, 2), 42);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(cmt1Tiff.AsSpan(4, 4), 8);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(cmt1Tiff.AsSpan(8, 2), 1);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(cmt1Tiff.AsSpan(10, 2), 0x0112);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(cmt1Tiff.AsSpan(12, 2), 3);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(cmt1Tiff.AsSpan(14, 4), 1);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(cmt1Tiff.AsSpan(18, 2), orientation);
        var cmt1Box = BuildIsoBox("CMT1", cmt1Tiff);

        // THMB v1 box (version 1 + flags + width + height + jpegSize + bytes)
        var thmbHeader = new byte[12];
        thmbHeader[0] = 1;
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16BigEndian(thmbHeader.AsSpan(4, 2), 160);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16BigEndian(thmbHeader.AsSpan(6, 2), 120);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(thmbHeader.AsSpan(8, 4), (uint)thmbJpeg.Length);
        var thmbBox = BuildIsoBox("THMB", ConcatBytes(thmbHeader, thmbJpeg));

        byte[] metaUuid = [0x85, 0xC0, 0xB6, 0x87, 0x82, 0x0F, 0x11, 0xE0, 0x81, 0x11, 0xF4, 0xCE, 0x46, 0x2B, 0x6A, 0x48];
        var metaUuidBox = BuildIsoBox("uuid", ConcatBytes(metaUuid, cmt1Box, thmbBox));

        // Top-level PRVW UUID box (matches Canon EOS R6 DIGIC X 8-byte prefix + inner PRVW box)
        byte[] prvwUuid = [0xEA, 0xF4, 0x2B, 0x5E, 0x1C, 0x98, 0x4B, 0x88, 0xB9, 0xFB, 0xB7, 0xDC, 0x40, 0x6E, 0x4D, 0x16];
        var prvwInnerHdr = new byte[16];
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16BigEndian(prvwInnerHdr.AsSpan(4, 2), 1);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16BigEndian(prvwInnerHdr.AsSpan(6, 2), 900);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16BigEndian(prvwInnerHdr.AsSpan(8, 2), 600);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(prvwInnerHdr.AsSpan(12, 4), (uint)prvwJpeg.Length);
        var prvwInnerBox = BuildIsoBox("PRVW", ConcatBytes(prvwInnerHdr, prvwJpeg));
        var prvwUuidBox = BuildIsoBox("uuid", ConcatBytes(prvwUuid, [0, 0, 0, 0, 0, 0, 0, 1], prvwInnerBox));

        var fakeCrxRaw = new byte[4096];
        fakeCrxRaw[0] = 0xFF; fakeCrxRaw[1] = 0x01; // Not a JPEG SOI!

        byte[] BuildTrack(long chunkOffset, int sampleLen)
        {
            byte[] offsetBox;
            if (useCo64)
            {
                var p = new byte[16];
                System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(p.AsSpan(4, 4), 1);
                System.Buffers.Binary.BinaryPrimitives.WriteUInt64BigEndian(p.AsSpan(8, 8), (ulong)chunkOffset);
                offsetBox = BuildIsoBox("co64", p);
            }
            else
            {
                var p = new byte[12];
                System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(p.AsSpan(4, 4), 1);
                System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(p.AsSpan(8, 4), (uint)chunkOffset);
                offsetBox = BuildIsoBox("stco", p);
            }
            var stszPayload = new byte[16];
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(stszPayload.AsSpan(8, 4), 1);
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(stszPayload.AsSpan(12, 4), (uint)sampleLen);
            var stsz = BuildIsoBox("stsz", stszPayload);
            var stbl = BuildIsoBox("stbl", ConcatBytes(stsz, offsetBox));
            var minf = BuildIsoBox("minf", stbl);
            var mdia = BuildIsoBox("mdia", minf);
            return BuildIsoBox("trak", mdia);
        }

        // Two-pass build so mdat absolute offsets are exact.
        var dummyMoov = BuildIsoBox("moov", ConcatBytes(metaUuidBox, BuildTrack(0, fullJpeg.Length), BuildTrack(0, fakeCrxRaw.Length)));
        var mdatPayloadStart = (long)ftyp.Length + dummyMoov.Length + prvwUuidBox.Length + 8;
        var moov = BuildIsoBox("moov", ConcatBytes(metaUuidBox, BuildTrack(mdatPayloadStart, fullJpeg.Length), BuildTrack(mdatPayloadStart + fullJpeg.Length, fakeCrxRaw.Length)));
        var mdat = BuildIsoBox("mdat", ConcatBytes(fullJpeg, fakeCrxRaw));
        return ConcatBytes(ftyp, moov, prvwUuidBox, mdat);
    }

    private static void WriteTiffEntry(Span<byte> dest, ushort tag, ushort type, uint count, uint value)
    {
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(dest.Slice(0, 2), tag);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(dest.Slice(2, 2), type);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(dest.Slice(4, 4), count);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(dest.Slice(8, 4), value);
    }

    private static byte[] BuildCr2Fixture(byte[] fullJpeg, byte[] thumbJpeg, ushort orientation)
    {
        // Fake lossless JPEG (SOF3 0xFF 0xC3) representing CR2 IFD3 RAW sensor strip.
        var losslessRaw = new byte[256];
        losslessRaw[0] = 0xFF; losslessRaw[1] = 0xD8; losslessRaw[2] = 0xFF; losslessRaw[3] = 0xC3;
        losslessRaw[4] = 0x00; losslessRaw[5] = 0x0B; losslessRaw[6] = 14; losslessRaw[8] = 0x20; losslessRaw[10] = 0x30; losslessRaw[11] = 4;

        // Layout: Header(16) | IFD0(4 entries=54) | IFD1(2 entries=30) | IFD2(3 entries=42) | fullJpeg | thumbJpeg | losslessRaw
        const int ifd0Off = 16;
        const int ifd1Off = ifd0Off + 2 + 4 * 12 + 4;
        const int ifd2Off = ifd1Off + 2 + 2 * 12 + 4;
        const int dataOff = ifd2Off + 2 + 3 * 12 + 4;
        var fullOff = dataOff;
        var thumbOff = fullOff + fullJpeg.Length;
        var rawOff = thumbOff + thumbJpeg.Length;
        var result = new byte[rawOff + losslessRaw.Length];
        result[0] = (byte)'I'; result[1] = (byte)'I';
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(2, 2), 42);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(4, 4), ifd0Off);
        result[8] = (byte)'C'; result[9] = (byte)'R'; result[10] = 2;

        // IFD0: Compression=6, StripOffsets, Orientation, StripByteCounts -> next IFD1
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(ifd0Off, 2), 4);
        WriteTiffEntry(result.AsSpan(ifd0Off + 2, 12), 0x0103, 3, 1, 6);
        WriteTiffEntry(result.AsSpan(ifd0Off + 14, 12), 0x0111, 4, 1, (uint)fullOff);
        WriteTiffEntry(result.AsSpan(ifd0Off + 26, 12), 0x0112, 3, 1, orientation);
        WriteTiffEntry(result.AsSpan(ifd0Off + 38, 12), 0x0117, 4, 1, (uint)fullJpeg.Length);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(ifd0Off + 50, 4), ifd1Off);

        // IFD1: Thumbnail (0x0201 / 0x0202) -> next IFD2
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(ifd1Off, 2), 2);
        WriteTiffEntry(result.AsSpan(ifd1Off + 2, 12), 0x0201, 4, 1, (uint)thumbOff);
        WriteTiffEntry(result.AsSpan(ifd1Off + 14, 12), 0x0202, 4, 1, (uint)thumbJpeg.Length);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(ifd1Off + 26, 4), ifd2Off);

        // IFD2: Lossless SOF3 RAW strip (must be rejected by TryInspectJpegHeader)
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(ifd2Off, 2), 3);
        WriteTiffEntry(result.AsSpan(ifd2Off + 2, 12), 0x0103, 3, 1, 6);
        WriteTiffEntry(result.AsSpan(ifd2Off + 14, 12), 0x0111, 4, 1, (uint)rawOff);
        WriteTiffEntry(result.AsSpan(ifd2Off + 26, 12), 0x0117, 4, 1, (uint)losslessRaw.Length);

        fullJpeg.CopyTo(result, fullOff);
        thumbJpeg.CopyTo(result, thumbOff);
        losslessRaw.CopyTo(result, rawOff);
        return result;
    }

    private static byte[] BuildTiffSubIfdRawFixture(byte[] mediumJpeg, byte[] fullJpeg, ushort orientation)
    {
        // Header(8) | IFD0(2 entries=30) | SubIFD array(8) | SubIFD1(2 entries=30) | SubIFD2(2 entries=30) | mediumJpeg | fullJpeg
        const int ifd0Off = 8;
        const int subArrayOff = ifd0Off + 2 + 2 * 12 + 4;
        const int sub1Off = subArrayOff + 8;
        const int sub2Off = sub1Off + 2 + 2 * 12 + 4;
        const int medOff = sub2Off + 2 + 2 * 12 + 4;
        var fullOff = medOff + mediumJpeg.Length;
        var result = new byte[fullOff + fullJpeg.Length];
        result[0] = (byte)'I'; result[1] = (byte)'I';
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(2, 2), 42);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(4, 4), ifd0Off);

        System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(ifd0Off, 2), 2);
        WriteTiffEntry(result.AsSpan(ifd0Off + 2, 12), 0x0112, 3, 1, orientation);
        WriteTiffEntry(result.AsSpan(ifd0Off + 14, 12), 0x014A, 4, 2, subArrayOff);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(subArrayOff, 4), sub1Off);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(subArrayOff + 4, 4), sub2Off);

        System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(sub1Off, 2), 2);
        WriteTiffEntry(result.AsSpan(sub1Off + 2, 12), 0x0201, 4, 1, (uint)medOff);
        WriteTiffEntry(result.AsSpan(sub1Off + 14, 12), 0x0202, 4, 1, (uint)mediumJpeg.Length);

        System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(sub2Off, 2), 2);
        WriteTiffEntry(result.AsSpan(sub2Off + 2, 12), 0x0201, 4, 1, (uint)fullOff);
        WriteTiffEntry(result.AsSpan(sub2Off + 14, 12), 0x0202, 4, 1, (uint)fullJpeg.Length);

        mediumJpeg.CopyTo(result, medOff);
        fullJpeg.CopyTo(result, fullOff);
        return result;
    }

    private static byte[] BuildArwFixture(byte[] previewJpeg, ushort orientation)
    {
        const int ifd0Off = 8;
        const int jpegOff = ifd0Off + 2 + 3 * 12 + 4;
        var result = new byte[jpegOff + previewJpeg.Length];
        result[0] = (byte)'I'; result[1] = (byte)'I';
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(2, 2), 42);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(4, 4), ifd0Off);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(ifd0Off, 2), 3);
        WriteTiffEntry(result.AsSpan(ifd0Off + 2, 12), 0x0112, 3, 1, orientation);
        WriteTiffEntry(result.AsSpan(ifd0Off + 14, 12), 0x0201, 4, 1, jpegOff);
        WriteTiffEntry(result.AsSpan(ifd0Off + 26, 12), 0x0202, 4, 1, (uint)previewJpeg.Length);
        previewJpeg.CopyTo(result, jpegOff);
        return result;
    }

    private static byte[] BuildRafFixture(byte[] embeddedJpeg)
    {
        const int jpegOff = 128;
        var result = new byte[jpegOff + embeddedJpeg.Length];
        System.Text.Encoding.ASCII.GetBytes("FUJIFILMCCD-RAW ", result.AsSpan(0, 16));
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(result.AsSpan(84, 4), jpegOff);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(result.AsSpan(88, 4), (uint)embeddedJpeg.Length);
        embeddedJpeg.CopyTo(result, jpegOff);
        return result;
    }

    private static byte[] BuildRw2Fixture(byte[] embeddedJpeg, ushort orientation)
    {
        const int ifd0Off = 8;
        const int jpegOff = ifd0Off + 2 + 2 * 12 + 4;
        var result = new byte[jpegOff + embeddedJpeg.Length];
        result[0] = (byte)'I'; result[1] = (byte)'I';
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(2, 2), 0x0055);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(4, 4), ifd0Off);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(ifd0Off, 2), 2);
        WriteTiffEntry(result.AsSpan(ifd0Off + 2, 12), 0x002E, 7, (uint)embeddedJpeg.Length, jpegOff);
        WriteTiffEntry(result.AsSpan(ifd0Off + 14, 12), 0x0112, 3, 1, orientation);
        embeddedJpeg.CopyTo(result, jpegOff);
        return result;
    }

    private static byte[] BuildOrfFixture(byte[] embeddedJpeg, ushort orientation)
    {
        // Header(8) | IFD0(2 entries=30) | ExifIFD(1 entry=18) | MakerNote("OLYMPUS\0II\x03\x00" + 1 entry=30) | CameraSettings IFD(2 entries=30) | embeddedJpeg
        const int ifd0Off = 8;
        const int exifOff = ifd0Off + 2 + 2 * 12 + 4;
        const int makerOff = exifOff + 2 + 12 + 4;
        const int csOff = makerOff + 12 + 2 + 12 + 4;
        const int jpegOff = csOff + 2 + 2 * 12 + 4;
        var result = new byte[jpegOff + embeddedJpeg.Length];
        result[0] = (byte)'I'; result[1] = (byte)'I';
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(2, 2), 0x4F52);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(4, 4), ifd0Off);

        System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(ifd0Off, 2), 2);
        WriteTiffEntry(result.AsSpan(ifd0Off + 2, 12), 0x0112, 3, 1, orientation);
        WriteTiffEntry(result.AsSpan(ifd0Off + 14, 12), 0x8769, 4, 1, exifOff);

        System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(exifOff, 2), 1);
        WriteTiffEntry(result.AsSpan(exifOff + 2, 12), 0x927C, 7, (uint)(result.Length - makerOff), makerOff);

        System.Text.Encoding.ASCII.GetBytes("OLYMPUS\0II", result.AsSpan(makerOff, 10));
        result[makerOff + 10] = 3;
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(makerOff + 12, 2), 1);
        WriteTiffEntry(result.AsSpan(makerOff + 14, 12), 0x2020, 4, 1, csOff - makerOff);

        System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(csOff, 2), 2);
        WriteTiffEntry(result.AsSpan(csOff + 2, 12), 0x0101, 4, 1, jpegOff - makerOff);
        WriteTiffEntry(result.AsSpan(csOff + 14, 12), 0x0102, 4, 1, (uint)embeddedJpeg.Length);

        embeddedJpeg.CopyTo(result, jpegOff);
        return result;
    }
    private sealed class InlineProgress(Action<OperationProgress> action) : IProgress<OperationProgress> { public void Report(OperationProgress value) => action(value); }
    private sealed class FakeDialogs : IDialogService
    {
        public bool Confirm { get; set; }
        public string ReportPath { get; set; } = "";
        public List<string> Errors { get; } = [];
        public string ClipboardText { get; private set; } = "";
        public string RevealedPath { get; private set; } = "";
        public string PreviewedPath { get; private set; } = "";
        public IReadOnlyList<PhotoFile> PreviewedList { get; private set; } = [];
        public int ConfirmedCount { get; private set; }
        public int SoundCount { get; private set; }
        public string[]? ReviewSources { get; set; }
        public bool ConfirmClearSession { get; set; }
        public string ReviewNameListPath { get; set; } = "";
        public string? SelectTextFile() => null;
        public string[]? SelectReviewSources(string? initialFolder) => ReviewSources;
        public string? SelectFolder(string title) => null;
        public string? SaveReport() => ReportPath;
        public string? SaveReviewNameList(string suggestedName) => string.IsNullOrWhiteSpace(ReviewNameListPath) ? null : ReviewNameListPath;
        public bool ConfirmCopy(int count, string source, string destination, string policy) { ConfirmedCount = count; return Confirm; }
        public bool ConfirmClearReviewSession() => ConfirmClearSession;
        public void ShowError(string message) => Errors.Add(message);
        public string OpenedFolder { get; private set; } = "";
        public void OpenFolder(string path) => OpenedFolder = path;
        public void CopyText(string text) => ClipboardText = text;
        public void RevealFile(string path) => RevealedPath = path;
        public void ShowPreview(PhotoFile file) => PreviewedPath = file.FullPath;
        public void ShowPreview(PhotoFile file, IReadOnlyList<PhotoFile> files) { ShowPreview(file); PreviewedList = files; }
        public void PlayCompletionSound() => SoundCount++;
        public void OpenWindowsThumbnailCleanup() { }
    }
}

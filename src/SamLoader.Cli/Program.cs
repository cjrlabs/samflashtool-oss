using System.Diagnostics;
using SamLoader.Cli;
using SamLoader.Core.Fus;
using SamLoader.Core.Odin;
using SamLoader.Core.Pit;
using SamLoader.Core.Usb;

return await Cli.RunAsync(args);

internal static class Cli
{
    private const string Usage = """
        Download and flash firmware for Samsung devices
    
        Usage: samloader [OPTIONS] <COMMAND>
    
        Commands:
          download         Download firmware
          check-update     Check available versions
          detect           Indicates whether or not a download mode device can be detected
          dump-pit         Dumps the connected device's PIT file to the specified output file
          print-pit        Prints the contents of a PIT file in a human readable format
          flash            Flashes one or more firmware files to your phone
          verify-md5       Verifies the MD5 checksum of one or more .tar.md5 files
          reboot-download  Boot a connected Samsung device into download mode
          help             Print this message
    
        Options:
              --verbose                    Enable verbose output
              --usb-backend <BACKEND>      The USB backend to use [possible values: vcom, mock]
              --port <PORT>                Serial port for the vcom backend (auto-detected if omitted)
          -h, --help                       Print help
          -V, --version                    Print version
    
        download:      -m/--model <MODEL> -r/--region <CSC> [-v/--version <VER>] [-j/--threads <N>=8]
                       [-d/--out-dir <DIR>] [-o/--out-file <FILE>] [-f/--force]
        check-update:  -m/--model <MODEL> -r/--region <CSC> [-a/--all]
        detect:        [--wait] [--json]
        dump-pit:      --output <FILE> [--wait] [--no-reboot | --redownload]
        print-pit:     [-f/--file <PIT>] [--wait] [--no-reboot | --redownload]
        flash:         [-b/--BL <tar>] [-a/--AP <tar>] [-c/--CP <tar>] [-s/--CSC <tar>] [-u/--USERDATA <tar>]
                       [-p/--partition <NAME|ID> <FILE>]... [-f/--file <FILE>]... [--pit <PIT>]
                       [-e/--erase] [--skip-size-check] [--skip-md5] [--csc-code <CODE>]
                       [--wait] [--no-reboot | --redownload]
        verify-md5:    <FILE>...
        """;

    private sealed class Args(string[] raw)
    {
        private readonly List<string> _items = raw.ToList();

        public bool Flag(params string[] names)
        {
            var found = false;
            foreach (var n in names)
            {
                while (_items.Remove(n))
                    found = true;
            }
            return found;
        }

        public string? Value(params string[] names)
        {
            for (var i = 0; i < _items.Count; i++)
            {
                if (!names.Contains(_items[i]))
                    continue;
                if (i + 1 >= _items.Count)
                    throw new ArgumentException($"Missing value for {_items[i]}");
                var v = _items[i + 1];
                _items.RemoveRange(i, 2);
                return v;
            }
            return null;
        }

        public List<string> Values(params string[] names)
        {
            var result = new List<string>();
            while (Value(names) is { } v)
                result.Add(v);
            return result;
        }

        public List<(string, string)> Pairs(params string[] names)
        {
            var result = new List<(string, string)>();
            for (var i = 0; i < _items.Count;)
            {
                if (names.Contains(_items[i]))
                {
                    if (i + 2 >= _items.Count)
                        throw new ArgumentException($"{_items[i]} requires <PARTITION> <FILE>");
                    result.Add((_items[i + 1], _items[i + 2]));
                    _items.RemoveRange(i, 3);
                }
                else
                {
                    i++;
                }
            }
            return result;
        }

        public string Required(params string[] names) =>
            Value(names) ?? throw new ArgumentException($"The argument {names[^1]} is required");

        public List<string> Rest => _items;
    }

    private static void Error(string message) => Console.Error.WriteLine($"ERROR: {message}");

    public static async Task<int> RunAsync(string[] argv)
    {
        var args = new Args(argv);
        if (argv.Length == 0 || args.Flag("-h", "--help", "help"))
        {
            Console.WriteLine(Usage);
            return argv.Length == 0 ? 2 : 0;
        }
        if (args.Flag("-V", "--version"))
        {
            Console.WriteLine($"samloader {typeof(Cli).Assembly.GetName().Version?.ToString(3)}");
            return 0;
        }

        try
        {
            var verbose = args.Flag("--verbose");
            var backendName = args.Value("--usb-backend");
            var backend = backendName switch
            {
                null => DeviceManager.DefaultBackend,
                "vcom" => UsbBackend.Vcom,
                "mock" => UsbBackend.Mock,
                _ => throw new ArgumentException($"Invalid USB backend '{backendName}'"),
            };
            var conn = new DeviceConnectionOptions
            {
                Backend = backend,
                SerialPort = args.Value("--port"),
                Verbose = verbose,
            };

            if (args.Rest.Count == 0)
                throw new ArgumentException("No command given");
            var command = args.Rest[0];
            args.Rest.RemoveAt(0);

            using var cts = new CancellationTokenSource();
            Console.CancelKeyPress += (_, e) =>
            {
                e.Cancel = true;
                cts.Cancel();
            };

            return command switch
            {
                "download" => await DownloadAsync(args, verbose, cts.Token),
                "check-update" => await CheckUpdateAsync(args, cts.Token),
                "detect" => await DetectAsync(args, conn, cts.Token),
                "dump-pit" => await DumpPitAsync(args, conn, cts.Token),
                "print-pit" => await PrintPitAsync(args, conn, cts.Token),
                "flash" => await FlashAsync(args, conn, cts.Token),
                "verify-md5" => VerifyMd5(args),
                "reboot-download" => RebootDownload(conn),
                _ => throw new ArgumentException($"Unknown command '{command}'"),
            };
        }
        catch (ArgumentException e)
        {
            Error(e.Message);
            Console.Error.WriteLine("\nFor more information, try '--help'.");
            return 2;
        }
        catch (OperationCanceledException)
        {
            Console.Error.WriteLine("\nAborted.");
            return 130;
        }
        catch (Exception e) when (e is OdinException or FlashException or FusException or PitParseException
                                      or HttpRequestException or IOException or InvalidDataException
                                      or TimeoutException or UnauthorizedAccessException)
        {
            Console.WriteLine();
            Error(e.Message);
            return 1;
        }
    }

    private static RebootMode GetRebootMode(Args args)
    {
        var noReboot = args.Flag("--no-reboot");
        var redownload = args.Flag("--redownload");
        if (noReboot && redownload)
            throw new ArgumentException("--no-reboot cannot be used with --redownload");
        return redownload ? RebootMode.Download : noReboot ? RebootMode.None : RebootMode.Normal;
    }

    private static async Task WaitIfRequested(Args args, DeviceConnectionOptions conn, IFlashProgress progress,
        CancellationToken ct)
    {
        if (args.Flag("--wait"))
            await DeviceManager.WaitForDeviceAsync(conn.Backend, progress, ct);
        ct.ThrowIfCancellationRequested();
    }

    private static async Task<int> DownloadAsync(Args args, bool verbose, CancellationToken ct)
    {
        var model = args.Required("-m", "--model");
        var region = args.Required("-r", "--region");
        var version = args.Value("-v", "--version");
        var threads = int.Parse(args.Value("-j", "--threads") ?? "8");
        var outDir = args.Value("-d", "--out-dir");
        var outFile = args.Value("-o", "--out-file");
        var force = args.Flag("-f", "--force");

        using var client = await FusClient.CreateAsync(ct);
        if (version == null)
        {
            try
            {
                version = (await client.FetchHistoryAsync(model, region, ct)).Latest;
            }
            catch (Exception e) when (e is FusException or HttpRequestException)
            {
                version = (await FusClient.FetchVersionXmlAsync(model, region, ct)).Latest;
            }
        }

        var info = await client.FetchBinaryInfoAsync(model, region, version, ct);
        Console.WriteLine($"Firmware Version: {info.Version}");

        var target = outFile ?? (outDir != null ? Path.Combine(outDir, info.DecryptedFilename) : info.DecryptedFilename);
        Console.WriteLine($"Downloading {info.Filename} to {target}");

        var progress = new ConsoleProgress(verbose);
        progress.Begin("");
        await FirmwareDownloader.DownloadAsync(client, target, new DownloadOptions { Threads = threads, Force = force },
            progress, ct);
        progress.Finish();
        return 0;
    }

    private static async Task<int> CheckUpdateAsync(Args args, CancellationToken ct)
    {
        var model = args.Required("-m", "--model");
        var region = args.Required("-r", "--region");
        var all = args.Flag("-a", "--all");

        var info = await FusClient.FetchVersionsAsync(model, region, ct);
        if (!all)
        {
            Console.WriteLine(info.Latest);
            return 0;
        }

        Console.WriteLine("Latest Stable Version:");
        Console.WriteLine(info.Latest);
        if (info.Previous.Count > 0)
        {
            Console.WriteLine("\nPrevious Stable Versions (sorted from new to old):");
            foreach (var v in info.Previous) Console.WriteLine(v);
        }
        if (info.Beta.Count > 0)
        {
            Console.WriteLine("\nBeta Versions (sorted from new to old):");
            foreach (var v in info.Beta) Console.WriteLine(v);
        }
        return 0;
    }

    private static async Task<int> DetectAsync(Args args, DeviceConnectionOptions conn, CancellationToken ct)
    {
        var json = args.Flag("--json");
        var progress = new ConsoleProgress(conn.Verbose);
        await WaitIfRequested(args, conn, progress, ct);

        if (!DeviceManager.Detect(conn.Backend))
        {
            Error("Failed to detect compatible download-mode device.");
            return 1;
        }

        try
        {
            var info = DeviceManager.QueryDeviceInfo(conn.Backend, conn.SerialPort);
            if (json)
            {
                Console.WriteLine(info.ToJson());
            }
            else
            {
                Console.WriteLine("Device detected (Download mode)");
                Console.Write(info);
            }
        }
        catch (OdinException)
        {
            Console.WriteLine(json ? "{\"modelName\":\"\",\"serialNumber\":\"\"}" : "Device detected (Download mode)");
        }
        return 0;
    }

    private static async Task<int> DumpPitAsync(Args args, DeviceConnectionOptions conn, CancellationToken ct)
    {
        var output = args.Required("--output");
        var reboot = GetRebootMode(args);
        var progress = new ConsoleProgress(conn.Verbose);
        await WaitIfRequested(args, conn, progress, ct);

        var data = await Task.Run(() => OdinOperations.DumpPit(conn, reboot, progress), ct);
        await File.WriteAllBytesAsync(output, data, ct);
        return 0;
    }

    private static async Task<int> PrintPitAsync(Args args, DeviceConnectionOptions conn, CancellationToken ct)
    {
        var file = args.Value("-f", "--file");
        var reboot = GetRebootMode(args);
        if (file != null)
        {
            Console.WriteLine(PitData.Load(file));
            return 0;
        }

        var progress = new ConsoleProgress(conn.Verbose);
        await WaitIfRequested(args, conn, progress, ct);
        var pit = await Task.Run(() => OdinOperations.ReadPit(conn, reboot, progress), ct);
        Console.WriteLine(pit);
        return 0;
    }

    private static async Task<int> FlashAsync(Args args, DeviceConnectionOptions conn, CancellationToken ct)
    {
        var reboot = GetRebootMode(args);
        var erase = args.Flag("-e", "--erase");
        var skipSize = args.Flag("--skip-size-check");
        var skipMd5 = args.Flag("--skip-md5");
        var pit = args.Value("--pit");
        var csc = args.Value("--csc-code");

        var packages = new List<string>();
        foreach (var opt in new[] { ("-b", "--BL"), ("-a", "--AP"), ("-c", "--CP"), ("-s", "--CSC"), ("-u", "--USERDATA") })
        {
            if (args.Value(opt.Item1, opt.Item2) is { } p)
                packages.Add(p);
        }

        var partitions = args.Pairs("-p", "--partition")
            .Select(p => new PartitionFile(p.Item1.ToUpperInvariant(), p.Item2)).ToList();
        partitions.AddRange(args.Values("-f", "--file").Select(f => new PartitionFile(null, f)));

        var options = new FlashOptions
        {
            Packages = packages,
            Partitions = partitions,
            PitPath = pit,
            RebootMode = reboot,
            SkipSizeCheck = skipSize,
            SkipMd5 = skipMd5,
            Erase = erase,
            SalesCode = csc,
        };

        var progress = new ConsoleProgress(conn.Verbose);
        await WaitIfRequested(args, conn, progress, ct);
        await Task.Run(() => OdinOperations.Flash(conn, options, progress, ct), ct);
        return 0;
    }

    private static int VerifyMd5(Args args)
    {
        if (args.Rest.Count == 0)
            throw new ArgumentException("The argument <FILE>... is required");
        var ok = true;
        var progress = new ConsoleProgress(false);
        foreach (var file in args.Rest)
        {
            try
            {
                Md5Verifier.VerifyFooter(file, progress);
            }
            catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                Error($"MD5 verification failed for \"{file}\": {e.Message}");
                ok = false;
            }
        }
        return ok ? 0 : 1;
    }

    private static int RebootDownload(DeviceConnectionOptions conn)
    {
        DeviceManager.RebootToDownloadMode(conn.Backend, conn.SerialPort);
        return 0;
    }
}

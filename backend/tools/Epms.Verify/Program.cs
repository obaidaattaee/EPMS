namespace EpmsVerify;

/// <summary>epms-verify pack.zip [--cert published.pem] [--anchor anchor.json] [--json]. Exit codes: 0 verified, 1 verification failed, 2 usage error.</summary>
public static class Cli
{
    public static int Main(string[] args)
    {
        if (args.Length == 0 || args[0] is "-h" or "--help")
        {
            Console.WriteLine("""
                epms-verify — verify an EPMS evidence pack offline / التحقق من حزمة أدلة EPMS دون اتصال

                Usage: epms-verify <pack.zip> [--cert <published.pem>] [--anchor <anchor.json>] [--json]
                  --cert    pin the signer to your organisation's published certificate (otherwise the signer is only reported)
                  --anchor  check a downloaded daily anchor object against the manifest's anchor reference
                  --json    machine-readable output

                الاستخدام: epms-verify <pack.zip> [--cert <الشهادة المنشورة>] [--anchor <ملف المرساة>] [--json]
                Exit codes / رموز الخروج: 0 verified / تم التحقق · 1 failed / فشل · 2 usage / خطأ في الاستخدام
                """);
            return args.Length == 0 ? 2 : 0;
        }

        static string? Opt(string[] args, string name)
        {
            var i = Array.IndexOf(args, name);
            return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
        }

        if (!File.Exists(args[0])) { Console.Error.WriteLine($"File not found: {args[0]}"); return 2; }
        var certPath = Opt(args, "--cert");
        var result = Verifier.VerifyPack(args[0], certPath is null ? null : File.ReadAllText(certPath), Opt(args, "--anchor"));
        if (args.Contains("--json"))
            Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(result, new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
        else
        {
            foreach (var m in result.Messages) Console.WriteLine(m);
            Console.WriteLine(result.Ok ? "VERIFIED" : "NOT VERIFIED");
        }
        return result.Ok ? 0 : 1;
    }
}

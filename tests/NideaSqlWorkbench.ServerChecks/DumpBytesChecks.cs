using System.Text;
using NideaSqlWorkbench.Core.Transfer;
using static NideaSqlWorkbench.ServerChecks.CheckContext;

namespace NideaSqlWorkbench.ServerChecks;

/// <summary>Restoring other tools' dumps: raw BLOB bytes and text in other character sets come back byte for byte.</summary>
internal static class DumpBytesChecks
{
    private static readonly Encoding Latin1 = Encoding.Latin1;

    public static void Run(CheckContext c)
    {
        var all = Enumerable.Range(0, 256).Select(i => (byte)i).ToArray();
        // mysqldump's escapes
        static byte[] Escaped(byte[] raw) => [.. raw.SelectMany(b => b switch
        {
            0 => "\\0"u8.ToArray(), (byte)'\n' => "\\n"u8.ToArray(), (byte)'\r' => "\\r"u8.ToArray(), (byte)'\\' => "\\\\"u8.ToArray(),
            (byte)'\'' => "\\'"u8.ToArray(), (byte)'"' => "\\\""u8.ToArray(), 0x1a => "\\Z"u8.ToArray(), _ => new[] { b },
        })];
        const string create = "CREATE TABLE t(id int primary key, b longblob, s varchar(50) CHARACTER SET utf8mb4, l varchar(50) CHARACTER SET latin1);\n";
        var hex = Convert.ToHexString(all);

        byte[] Dump(string head, params object[] parts) =>
            [.. Latin1.GetBytes(head), .. parts.SelectMany(p => p as byte[] ?? Latin1.GetBytes((string)p))];
        void Load(string name, byte[] dump, string? charset = null, bool errors = false)
        {
            var file = Path.Combine(c.Folder, "x.sql");
            File.WriteAllBytes(file, dump);
            c.Sql($"DROP DATABASE IF EXISTS {c.Other}");
            var log = new List<string>();
            try
            {
                Await(Task.Run(() => new DumpRestorer(c.Endpoint).RestoreAsync(
                    new RestoreOptions { Files = [file], TargetSchema = c.Other, ForceTargetSchema = true, FileCharset = charset }, null, log.Add, default)));
            }
            catch (RestoreException) { }
            c.Check($"{name}: {(errors ? "refused, not damaged" : "no errors")}", log.Count > 0 == errors, string.Join("\n", log));
        }
        string Row(int id) => c.Value($"SELECT CONCAT_WS('/', HEX(b), HEX(s), HEX(l)) FROM {c.Other}.t WHERE id = {id}");

        var utf8 = Encoding.UTF8.GetBytes("é€😀");
        foreach (var (how, prefix) in new[] { ("_binary '…'", "_binary '"), ("plain '…'", "'") })
        {
            Load($"utf8mb4 dump, BLOB as {how}", Dump("/*!40101 SET NAMES utf8mb4 */;\n" + create + "INSERT INTO `t` VALUES (1," + prefix, Escaped(all), "','", utf8, "','", "é"u8.ToArray(), "'),(2,'plain','it\\'s','a');\n"));
            c.Same("  every byte the same", $"{hex}/{Convert.ToHexString(utf8)}/E9", Row(1));
            c.Same("  and the row after it", "706C61696E/69742773/61", Row(2));
            Load($"latin1 dump, BLOB as {how}", Dump("/*!40101 SET NAMES latin1 */;\n" + create + "INSERT INTO `t` VALUES (1," + prefix, Escaped(all), "','caf\xE9','caf\xE9');\n"));
            c.Same("  every byte the same", $"{hex}/636166C3A9/636166E9", Row(1));
        }
        Load("binary dump", Dump("SET NAMES binary;\n" + create + "INSERT INTO t VALUES (1,'", Escaped(all), "','", utf8, "','a');\n"));
        c.Same("  every byte the same", $"{hex}/{Convert.ToHexString(utf8)}/61", Row(1));
        Load("latin1 file that doesn't say so, told", Dump(create + "INSERT INTO t VALUES (1,'',  'caf\xE9','caf\xE9');\n"), "latin1");
        c.Same("  right", "/636166C3A9/636166E9", Row(1));
        Load("latin1 file that doesn't say so, not told", Dump(create + "INSERT INTO t VALUES (1,'',  'caf\xE9','a');\n"), errors: true);
        Load("greek dump", Dump("SET NAMES greek;\n" + create + "INSERT INTO t VALUES (1,'',  '\xE1\xE2','a');\n"));
        c.Same("  right", "/CEB1CEB2/61", Row(1));
        Load("sjis dump", Dump("SET NAMES sjis;\n" + create + "INSERT INTO t VALUES (1,'',  '\x95\x5C','a');\n"), errors: true);
        Load("UTF-16 file (PowerShell)", [0xFF, 0xFE, .. Encoding.Unicode.GetBytes(create + "INSERT INTO t VALUES (1,'','é€😀','a');\n")]);
        c.Same("  right", $"/{Convert.ToHexString(utf8)}/61", Row(1));
        Load("UTF-8 with a byte order mark", [0xEF, 0xBB, 0xBF, .. Encoding.UTF8.GetBytes(create + "INSERT INTO t VALUES (1,'','é€😀','a');\n")]);
        c.Same("  right", $"/{Convert.ToHexString(utf8)}/61", Row(1));

        // a routine and names in latin1, with the client charset switched around them as mysqldump does
        Load("latin1 names, comments, enums and routines", Dump("/*!40101 SET NAMES latin1 */;\n/*!40101 SET @saved_cs_client = @@character_set_client */;\n",
            "/*!50503 SET character_set_client = utf8mb4 */;\nCREATE TABLE `t\xC3\xA9`(`n\xC3\xA0` enum('\xC3\xA9','b') COMMENT 'caf\xC3\xA9');\n/*!40101 SET character_set_client = @saved_cs_client */;\n",
            "/*!50003 SET character_set_client = latin1 */ ;\nDELIMITER ;;\nCREATE FUNCTION f() RETURNS varchar(20) CHARSET utf8mb4 DETERMINISTIC BEGIN /* \xE9; */ RETURN 'caf\xE9'; END ;;\nDELIMITER ;\n",
            "INSERT INTO `t\xE9` VALUES('\xE9');\n"));
        c.Same("  right", "636166C3A9/C3A9/636166C3A9", c.Value($"SELECT CONCAT_WS('/', HEX({c.Other}.f()), HEX(`nà`), (SELECT HEX(COLUMN_COMMENT) FROM information_schema.COLUMNS WHERE TABLE_SCHEMA = '{c.Other}')) FROM {c.Other}.`té`"));

        // the server's own client is the judge: what it dumps, we load the same
        RealDump(c);
    }

    private static void RealDump(CheckContext c)
    {
        var container = Environment.GetEnvironmentVariable($"NSW_CHECK_CONTAINER_{c.Profile.Port}");
        if (container is null) return;
        c.Sql("CREATE TABLE r(id int primary key auto_increment, b longblob, s text CHARACTER SET utf8mb4, bits bit(9), g point)");
        for (var i = 0; i < 20; i++) c.Sql($"INSERT INTO r(b, s, bits, g) SELECT RANDOM_BYTES(700), 'naïve €{i} 😀 \\\\ '' \"', {i * 25}, POINT({i}.5, -{i})");
        foreach (var args in new[] { "", "--default-character-set=latin1", "--default-character-set=binary", "--skip-extended-insert", "--hex-blob" })
        {
            if (args.Contains("latin1")) c.Sql("UPDATE r SET s = CONCAT('naïve ', id)");   // what latin1 can hold
            var file = Path.Combine(c.Folder, "real.sql");
            using (var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("podman",
                       $"exec {container} mariadb-dump -uroot -pwbtest {args} {c.Schema} r") { RedirectStandardOutput = true })!)
            using (var fs = File.Create(file))
            {
                p.StandardOutput.BaseStream.CopyTo(fs);
                p.WaitForExit();
            }
            c.Sql($"DROP DATABASE IF EXISTS {c.Other}");
            var log = new List<string>();
            try { Await(Task.Run(() => new DumpRestorer(c.Endpoint).RestoreAsync(new RestoreOptions { Files = [file], TargetSchema = c.Other, ForceTargetSchema = true }, null, log.Add, default))); }
            catch (RestoreException) { }
            const string sums = "SELECT CONCAT(COUNT(*), GROUP_CONCAT(MD5(CONCAT(HEX(b), HEX(s), HEX(bits), HEX(g))) ORDER BY id)) FROM ";
            c.Check($"mariadb-dump {args}: loads the same", log.Count == 0 && c.Value(sums + c.Schema + ".r") == c.Value(sums + c.Other + ".r"), string.Join("\n", log));
        }
    }
}

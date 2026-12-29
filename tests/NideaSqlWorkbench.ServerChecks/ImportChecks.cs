using NideaSqlWorkbench.Core.Transfer;
using static NideaSqlWorkbench.ServerChecks.CheckContext;

namespace NideaSqlWorkbench.ServerChecks;

/// <summary>Table Data Import into a table that has rows already.</summary>
internal static class ImportChecks
{
    public static void Run(CheckContext c)
    {
        c.Sql("CREATE TABLE im(id int primary key, v varchar(3), d decimal(4,1), UNIQUE KEY uq(v))");
        string Rows() => c.Value("SELECT GROUP_CONCAT(id, v, d ORDER BY id) FROM im");
        string Import(string csv, DuplicateHandling duplicates, bool strict = true)
        {
            c.Sql("DELETE FROM im");
            c.Sql("INSERT INTO im VALUES(1, 'a', 1)");
            var path = Path.Combine(c.Folder, "in.csv");
            File.WriteAllText(path, "id,v,d\n" + csv);
            using var reader = TabularReader.Open(path, new TabularOptions());
            var options = new TableImportOptions
            {
                Schema = c.Schema, Table = "im", Columns = [new(0, "id"), new(1, "v"), new(2, "d")], Duplicates = duplicates, Strict = strict,
            };
            try { Await(Task.Run(() => new TableDataImporter(c.Endpoint).ImportAsync(reader, options, null, default))); return ""; }
            catch (TableImportException e) { return e.Message; }
        }

        c.Same("skipping rows whose key exists", "1a1.0,2b2.0", Import("1,x,9\n2,b,2\n3,b,3\n", DuplicateHandling.Skip) + Rows());
        c.Same("  a decimal is rounded, as by any INSERT", "1a1.0,2b2.3", Import("2,b,2.26\n", DuplicateHandling.Skip) + Rows());
        var error = Import("1,x,9\n2,abcdef,2\n", DuplicateHandling.Skip);
        c.Check("  a value too long is an error, not cut", error.Contains("at data row 2") && Rows() == "1a1.0", error + Rows());
        c.Same("  unless strict is off", "1a1.0,2abc2.0", Import("2,abcdef,2\n", DuplicateHandling.Skip, strict: false) + Rows());

        // more rows than go in one INSERT, nearly all duplicates, the bad one last
        var many = string.Concat(Enumerable.Range(1, 3500).Select(_ => "1,x,9\n"));
        c.Same("  thousands of duplicates", "1a1.0,2b2.0", Import(many + "2,b,2\n", DuplicateHandling.Skip) + Rows());
        error = Import(many + "2,abcdef,2\n", DuplicateHandling.Skip);
        c.Check("  a bad row after them", error.Contains("3,501") && Rows() == "1a1.0", error + Rows());
        c.Same("updating rows whose key exists", "1x9.0,2b2.0", Import("1,x,9\n2,b,2\n", DuplicateHandling.Replace) + Rows());
        error = Import("2,b,2\n1,x,9\n", DuplicateHandling.Error);
        c.Check("stopping at one", error.Contains("Duplicate") && Rows() == "1a1.0", error + Rows());
    }
}

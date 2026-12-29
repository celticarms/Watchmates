using System.IO.Compression;
using System.Xml.Linq;
using Watchmates;

static class SaveExtrasTest
{
    public static void Run()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            string Seed(params (string name, byte[] data)[] entries)
            {
                string path = Path.Combine(dir.FullName, Path.GetRandomFileName());
                using var z = ZipFile.Open(path, ZipArchiveMode.Create);
                foreach (var e in entries)
                {
                    using var s = z.CreateEntry(e.name).Open();
                    s.Write(e.data);
                }
                return path;
            }
            void Reject(string path)
            {
                try { _ = new SaveExtras(path); }
                catch (InvalidDataException) { return; }
                throw new Exception("Unsafe save accepted");
            }
            const string key = "example-data.xml";
            byte[] bytes = [0,1,255,3];
            string path = Seed((key,bytes));
            string? id = null;
            for (int i=1;i<=2;i++)
            {
                var extras = new SaveExtras(path);
                path = Seed(("World.xml",[1]));
                extras.Append(path);
                using var zip = ZipFile.OpenRead(path);
                using var stream = zip.GetEntry(key)!.Open();
                using var copy = new MemoryStream();
                stream.CopyTo(copy);
                using var own = zip.GetEntry("watchmates-data.xml")!.Open();
                var data = XElement.Load(own);
                id ??= data.Element("WorldId")!.Value;
                if (!bytes.SequenceEqual(copy.ToArray()) || id!=data.Element("WorldId")!.Value ||
                    (int)data.Element("Checkpoint")! != i || zip.Entries.Count!=3)
                    throw new Exception("Save metadata changed");
            }
            Reject(Seed((key,bytes),(key.ToUpperInvariant(),bytes)));
            Reject(Seed(("../"+key,bytes)));
            Reject(Seed((key,new byte[8388609])));
            Reject(Seed(("watchmates-data.xml",System.Text.Encoding.UTF8.GetBytes(
                $"<ModData><Schema>2</Schema><WorldId>{id}</WorldId><Checkpoint>1</Checkpoint></ModData>"))));
            Console.WriteLine("Save extras round trip and rejection tests passed");
        }
        finally { dir.Delete(true); }
    }
}

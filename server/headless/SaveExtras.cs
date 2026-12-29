using System.IO.Compression;
using System.Xml;
using System.Xml.Linq;
using System.Text;

namespace Watchmates;

// Read once from the private seed. Publish only after the native exporter closes its ZIP.
// Never extract, execute, or deserialize another mod's payload.
internal sealed class SaveExtras
{
    const string Own = "watchmates-data.xml";
    const int MaxTotal = 8 * 1024 * 1024;
    readonly Dictionary<string,byte[]> carry = new(StringComparer.OrdinalIgnoreCase);
    Guid world = Guid.NewGuid();
    long generation;

    internal SaveExtras(string path)
    {
        using var zip = ZipFile.OpenRead(path);
        if (zip.Entries.Count > 512) throw new InvalidDataException("Too many save entries");
        int remaining = MaxTotal;
        foreach (var entry in zip.Entries)
        {
            var key = entry.FullName;
            if (!key.EndsWith("-data.xml",StringComparison.OrdinalIgnoreCase)) continue;
            if (key.Length > 200 || key.Contains("..") || key.Any(c=>!char.IsAsciiLetterOrDigit(c) && c!='.' && c!='-' && c!='_')
                || entry.Length > remaining || !carry.TryAdd(key,[]))
                throw new InvalidDataException("Unsafe, duplicate or oversized mod data");
            var bytes = new byte[(int)entry.Length];
            using var input = entry.Open();
            input.ReadExactly(bytes);
            if (input.ReadByte()!=-1) throw new InvalidDataException("Bad mod data length");
            remaining -= bytes.Length;
            carry[key] = bytes;
        }
        if (carry.Remove(Own,out var metadata))
        {
            using var xml = XmlReader.Create(new MemoryStream(metadata),new XmlReaderSettings {
                XmlResolver=null, DtdProcessing=DtdProcessing.Prohibit, MaxCharactersInDocument=4096 });
            var root=XElement.Load(xml);
            if (root.Name!="ModData" || (string?)root.Element("Schema")!="1" ||
                !Guid.TryParseExact((string?)root.Element("WorldId"),"N",out world) || world==Guid.Empty ||
                !long.TryParse((string?)root.Element("Checkpoint"),out generation) || generation<1 || generation==long.MaxValue ||
                root.Elements().Count()!=3 || root.Elements().Any(e=>e.HasElements || e.HasAttributes) ||
                root.Attributes().Any(a=>a.Name!="Version"))
                throw new InvalidDataException("Unsupported Watchmates save metadata");
        }
        Console.WriteLine($"Watchmates data: world {world:N}, checkpoint {generation}, preserved entries {carry.Count}");
    }

    internal void Append(string path)
    {
        // Only one checkpoint can be in flight. Preserve the input world and .previous on failure.
        long next=checked(generation+1);
        var data=new XElement("ModData",new XAttribute("Version","0.32.0"),
            new XElement("Schema",1),new XElement("WorldId",world.ToString("N")),new XElement("Checkpoint",next));
        var own=Encoding.UTF8.GetBytes(data.ToString(SaveOptions.DisableFormatting));
        if (carry.Values.Sum(b=>b.Length)+own.Length>MaxTotal) throw new InvalidDataException("Mod data limit");
        using (var zip=ZipFile.Open(path,ZipArchiveMode.Update))
        {
            var names=zip.Entries.Select(e=>e.FullName).ToHashSet(StringComparer.OrdinalIgnoreCase);
            void Write(string key,byte[] bytes)
            {
                if(!names.Add(key)) throw new InvalidDataException("Duplicate mod data in exporter");
                using var stream=zip.CreateEntry(key,CompressionLevel.Fastest).Open();
                stream.Write(bytes);
            }
            foreach(var pair in carry) Write(pair.Key,pair.Value);
            Write(Own,own);
        }
        generation=next;
    }
}

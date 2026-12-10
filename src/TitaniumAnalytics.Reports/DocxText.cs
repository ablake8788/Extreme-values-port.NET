using System.IO.Compression;
using System.Text;
using System.Xml;

namespace TitaniumAnalytics.Reports;

/// <summary>read_reference_text: the text of a Word reference document (paragraphs, then table rows as "a | b | c"),
/// or of a plain text file.</summary>
public static class DocxText
{
    const string W = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";

    public static string Read(string? path)
    {
        if (string.IsNullOrEmpty(path) || !File.Exists(path)) return "";
        try
        {
            if (!path.EndsWith(".docx", StringComparison.OrdinalIgnoreCase)) return File.ReadAllText(path);
            using var zip = ZipFile.OpenRead(path);
            var entry = zip.GetEntry("word/document.xml");
            if (entry is null) return "";
            var doc = new XmlDocument { XmlResolver = null };
            using (var s = entry.Open())
            using (var xr = XmlReader.Create(s, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit }))
                doc.Load(xr);
            var ns = new XmlNamespaceManager(doc.NameTable);
            ns.AddNamespace("w", W);
            var body = doc.SelectSingleNode("/w:document/w:body", ns);
            if (body is null) return "";
            static string Text(XmlNode p, XmlNamespaceManager ns)
            {
                var sb = new StringBuilder();
                foreach (XmlNode n in p.SelectNodes(".//w:t|.//w:tab|.//w:br|.//w:cr", ns)!)
                    sb.Append(n.LocalName switch { "t" => n.InnerText, "tab" => "\t", _ => "\n" });
                return sb.ToString();
            }
            var parts = new List<string>();
            foreach (XmlNode p in body.SelectNodes("w:p", ns)!)
            {
                var t = Text(p, ns);
                if (t.Trim().Length > 0) parts.Add(t);
            }
            foreach (XmlNode tbl in body.SelectNodes("w:tbl", ns)!)
                foreach (XmlNode tr in tbl.SelectNodes("w:tr", ns)!)
                    parts.Add(string.Join(" | ", tr.SelectNodes("w:tc", ns)!.Cast<XmlNode>()
                        .Select(tc => string.Join("\n", tc.SelectNodes("w:p", ns)!.Cast<XmlNode>().Select(p => Text(p, ns))).Trim())));
            return string.Join("\n", parts);
        }
        catch (Exception) { return ""; }
    }
}

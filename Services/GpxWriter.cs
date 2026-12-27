using System.IO;
using System.Xml.Linq;

namespace GpxManager.Services;

public static class GpxWriter
{
    // Écrit d'abord à côté, puis remplace d'un coup : une panne ou un disque plein en cours d'écriture
    // ne peut pas abîmer le fichier. La version remplacée est gardée dans « <fichier>.bak ».
    public static void Save(XDocument doc, string path)
    {
        var tmp = path + ".tmp";
        try
        {
            using (var stream = new FileStream(tmp, FileMode.Create, FileAccess.Write))
            {
                doc.Save(stream);
                stream.Flush(flushToDisk: true);
            }

            if (File.Exists(path))
                File.Replace(tmp, path, path + ".bak", ignoreMetadataErrors: true);
            else
                File.Move(tmp, path);
        }
        catch
        {
            try { File.Delete(tmp); } catch { }
            throw;
        }
    }
}

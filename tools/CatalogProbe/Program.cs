using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using WmpDark.Metadata;

// Comprueba el proveedor "Local catalog" contra el catálogo real de la carpeta de datos.
// No abre la app: compila los mismos LocalCatalog.cs y MetadataModels.cs que usa WmpDark.
//   dotnet run --project tools/CatalogProbe -c Release

Console.OutputEncoding = new UTF8Encoding(false);

string root = FindRoot();
string catalogPath = LocalCatalogProvider.CatalogFile;

var casos = new[]
{
    new Caso("album del casete con guion",
        "Why We Worship - Father", "Vineyard Music", "You Are My Father",
        Espera.Acierto("Why We Worship: Father", 0.90, "1")),
    new Caso("album con sello compartido",
        "Give God The Highest Praise", "Clint Brown", "Give God The Highest Praise",
        Espera.Acierto("Give God The Highest Praise", 0.90, "15")),
    new Caso("album de CanZion con varias ediciones",
        "Amazing God", "Various Artists", "Amazing God",
        Espera.Acierto("Amazing God", 0.90, "3")),
    new Caso("otro volumen de la misma serie no debe pasar",
        "Songs of the Vineyard, Vol. 11; Bring Your Kingdom", "Various Artists", "Bring Your Kingdom",
        Espera.SinCandidatos),
    new Caso("album que no existe en ningun sello",
        "Album que no existe en ningun sello", "Nadie", "Nada",
        Espera.SinCandidatos),
    new Caso("sin album no se busca",
        "", "Vineyard Music", "Lord, I Lift Your Name on High",
        Espera.SinCandidatos),
};

var resultados = new List<object>();
int pasan = 0;

foreach (Caso caso in casos)
{
    var consulta = new MetadataQuery { Album = caso.Album, Artist = caso.Artista, Title = caso.Titulo };
    List<TagCandidate> salida = await new LocalCatalogProvider().SearchAsync(consulta, default);

    bool ok;
    string visto;

    if (caso.Espera.Silencio)
    {
        ok = salida.Count == 0;
        visto = salida.Count == 0 ? "0 candidatos" : salida.Count + " candidatos, primero: " + salida[0].Album;
    }
    else
    {
        TagCandidate? mejor = salida.FirstOrDefault();
        ok = mejor is not null
             && string.Equals(mejor.Album, caso.Espera.Album, StringComparison.OrdinalIgnoreCase)
             && mejor.Score >= caso.Espera.Minimo
             && mejor.CoverUrl.StartsWith("https://", StringComparison.Ordinal)
             && mejor.Detail.StartsWith("Local catalogue", StringComparison.Ordinal)
             && (caso.Espera.Pista.Length == 0 || mejor.Track == caso.Espera.Pista);
        visto = mejor is null
            ? "0 candidatos"
            : $"{mejor.Score:0.00} {mejor.Album} · pista {mejor.Track} · {mejor.Detail}";
    }

    if (ok)
    {
        pasan++;
    }

    Console.WriteLine($"{(ok ? "PASS" : "FAIL")}  {caso.Nombre}");
    Console.WriteLine($"      esperado: {caso.Espera.Texto} · visto: {visto}");

    resultados.Add(new
    {
        caso = caso.Nombre,
        album = caso.Album,
        esperado = caso.Espera.Texto,
        visto,
        ok
    });
}

string sello = Verdict(pasan == casos.Length, pasan, casos.Length);
Console.WriteLine();
Console.WriteLine($"catálogo: {catalogPath}");
Console.WriteLine(sello);

string reports = Path.Combine(root, "reports");
Directory.CreateDirectory(reports);
string selloArchivo = Path.Combine(reports, "local-catalog-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".json");

var evidencia = new
{
    cuando = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
    proveedor = "Local catalog",
    catalogo = new
    {
        ruta = catalogPath,
        existe = File.Exists(catalogPath),
        bytes = File.Exists(catalogPath) ? new FileInfo(catalogPath).Length : 0,
        sha1 = File.Exists(catalogPath) ? Sha1(catalogPath) : "",
        releases = ReleaseCount(catalogPath)
    },
    verdict = sello,
    pasan,
    total = casos.Length,
    casos = resultados
};

File.WriteAllText(selloArchivo, JsonSerializer.Serialize(evidencia, new JsonSerializerOptions { WriteIndented = true }));
File.WriteAllText(Path.Combine(reports, "local-catalog.txt"), sello + Environment.NewLine + selloArchivo + Environment.NewLine);
Console.WriteLine("evidencia: " + selloArchivo);

return pasan == casos.Length ? 0 : 1;

static string Verdict(bool ok, int pasan, int total)
{
    return ok
        ? $"VERDICT: PASS  {pasan}/{total} checks"
        : $"VERDICT: FAIL  {pasan}/{total} checks";
}

static int ReleaseCount(string path)
{
    try
    {
        using JsonDocument document = JsonDocument.Parse(File.ReadAllText(path));
        return document.RootElement.TryGetProperty("releases", out JsonElement rows)
               && rows.ValueKind == JsonValueKind.Array
            ? rows.GetArrayLength()
            : 0;
    }
    catch (Exception)
    {
        return 0;
    }
}

static string Sha1(string path)
{
    using FileStream stream = File.OpenRead(path);
    return Convert.ToHexString(SHA1.HashData(stream)).ToLowerInvariant();
}

static string FindRoot()
{
    string? dir = AppContext.BaseDirectory;
    while (dir is not null)
    {
        if (Directory.Exists(Path.Combine(dir, "src", "WmpDark")))
        {
            return dir;
        }

        dir = Directory.GetParent(dir)?.FullName;
    }

    return Directory.GetCurrentDirectory();
}

internal sealed record Caso(string Nombre, string Album, string Artista, string Titulo, Espera Espera);

internal sealed record Espera(bool Silencio, string Album, double Minimo, string Pista, string Texto)
{
    public static Espera SinCandidatos { get; } = new(true, "", 0, "", "ningún candidato");

    public static Espera Acierto(string album, double minimo, string pista)
    {
        return new Espera(false, album, minimo, pista,
            $"{album} con {minimo:0.00} o más, portada y pista {pista}");
    }
}

using System.Diagnostics;
using System.Text;
using LLama;
using LLama.Common;
using LLama.Sampling;
using Microsoft.Extensions.Logging.Abstractions;

Console.OutputEncoding = new UTF8Encoding(false);

string modelPath = args.Length > 0
    ? args[0]
    : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WmpDark", "models",
        "Qwen2.5-1.5B-Instruct-Q4_K_M.gguf");

string prompt = args.Length > 1
    ? File.ReadAllText(args[1])
    : """
      Corrige las etiquetas de este album. Trabaja SOLO con la evidencia que te doy.

      REGLAS
      - No inventes datos que no aparezcan en la evidencia: ni nombres, ni anos, ni titulos.
      - Si no puedes deducir un campo, dejalo vacio ("").
      - No cambies un valor que ya esta bien por otro que te guste mas.
      - Manten el idioma y la grafia de los nombres que ya existen.
      - Devuelve SOLO el JSON, sin explicaciones y sin bloques de codigo.

      ESQUEMA
      {"album":"","albumArtist":"","year":"","tracks":[{"file":"nombre exacto del archivo","title":"","artist":"","track":0}]}

      EVIDENCIA
      Album actual: "Sacrificio Vivo"
      Artista del album actual: "Iglesia Elim Sana Ana"
      Carpeta: "IDCESA-V2-SV-"
      Pistas:
      1. archivo="01 Unknown Artist - Track 1.wav"; titulo="Track 1"; artista="Unknown Artist"; artista del album="Iglesia Elim Sana Ana"; album="Sacrificio Vivo"; numero="1"; duracion=281s
      2. archivo="02 Unknown Artist - Track 2.wav"; titulo="Track 2"; artista="Unknown Artist"; artista del album="Iglesia Elim Sana Ana"; album="Sacrificio Vivo"; numero="2"; duracion=264s
      3. archivo="03 Unknown Artist - Track 3.wav"; titulo="Track 3"; artista="Unknown Artist"; artista del album="Iglesia Elim Sana Ana"; album="Sacrificio Vivo"; numero="3"; duracion=305s
      """;

Console.WriteLine("model: " + modelPath);
Console.WriteLine("size:  " + new FileInfo(modelPath).Length / 1024 / 1024 + " MB");

var parameters = new ModelParams(modelPath)
{
    ContextSize = 4096,
    GpuLayerCount = 0,
    Threads = Math.Max(2, Environment.ProcessorCount / 2)
};

var loadWatch = Stopwatch.StartNew();
using LLamaWeights weights = LLamaWeights.LoadFromFile(parameters);
Console.WriteLine($"loaded in {loadWatch.Elapsed.TotalSeconds:0.0}s · {weights.ParameterCount / 1_000_000}M params · context {weights.ContextSize}");

var executor = new StatelessExecutor(weights, parameters, NullLogger.Instance) { ApplyTemplate = true };

var inference = new InferenceParams
{
    MaxTokens = 400,
    AntiPrompts = new[] { "<|im_end|>", "<|endoftext|>" },
    SamplingPipeline = new DefaultSamplingPipeline { Temperature = 0.1f, TopP = 0.9f, RepeatPenalty = 1.05f }
};

var answer = new StringBuilder();
int tokens = 0;
var runWatch = Stopwatch.StartNew();

await foreach (string piece in executor.InferAsync(prompt, inference))
{
    answer.Append(piece);
    tokens++;
    Console.Write(piece);
}

runWatch.Stop();

using Process self = Process.GetCurrentProcess();
Console.WriteLine();
Console.WriteLine();
Console.WriteLine($"tokens: {tokens} · {runWatch.Elapsed.TotalSeconds:0.0}s · {tokens / Math.Max(0.001, runWatch.Elapsed.TotalSeconds):0.0} tok/s");
Console.WriteLine($"memory: private {self.PrivateMemorySize64 / 1024 / 1024} MB · peak {self.PeakWorkingSet64 / 1024 / 1024} MB");
Console.WriteLine("json:   " + (answer.ToString().TrimStart().StartsWith('{') ? "starts with {" : "NOT raw JSON"));

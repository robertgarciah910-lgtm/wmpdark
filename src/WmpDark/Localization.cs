using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;

namespace WmpDark
{
    /// <summary>One entry in the language picker.</summary>
    public sealed class UiLanguage
    {
        /// <summary>Two-letter code, or an empty string to follow Windows.</summary>
        public string Code { get; init; } = string.Empty;

        /// <summary>Shown in the list, always written in that language.</summary>
        public string Name { get; init; } = string.Empty;

        public string Description { get; init; } = string.Empty;
    }

    /// <summary>
    /// Interface language chosen inside the app. Unlike a Windows display-language change
    /// this only affects this process: the XAML and code strings are English, and this
    /// table swaps them for the chosen language's text when a window is shown.
    ///
    /// The English string is the lookup key, so no XAML had to be rewritten to make the
    /// shell translatable; anything missing from a table simply stays English.
    /// </summary>
    public static partial class Loc
    {
        /// <summary>Languages in <see cref="Rows"/> (English plus five translations).</summary>
        private static readonly string[] BaseCodes = { "de", "fr", "es", "it", "pt-BR" };

        /// <summary>Languages in <see cref="ExtraRows"/>, which lives in its own file.</summary>
        private static readonly string[] ExtraCodes = { "ru", "uk", "zh", "ar", "fa" };

        /// <summary>Every code that has a table, in report order.</summary>
        private static readonly string[] TableCodes =
            { "de", "fr", "es", "it", "pt-BR", "ru", "uk", "zh", "ar", "ar-PS", "fa" };

        public static IReadOnlyList<UiLanguage> Languages { get; } = new[]
        {
            new UiLanguage
            {
                Code = string.Empty,
                Name = "Windows language",
                Description = "Use whichever language Windows is set to, or English when it is not available here."
            },
            new UiLanguage { Code = "en", Name = "English", Description = "Interface text in English." },
            new UiLanguage { Code = "de", Name = "Deutsch", Description = "Oberfläche auf Deutsch." },
            new UiLanguage { Code = "fr", Name = "Français", Description = "Interface en français." },
            new UiLanguage { Code = "es", Name = "Español", Description = "Interfaz en español." },
            new UiLanguage { Code = "it", Name = "Italiano", Description = "Interfaccia in italiano." },
            new UiLanguage { Code = "pt-BR", Name = "Português (Brasil)", Description = "Interface em português." },
            new UiLanguage { Code = "ru", Name = "Русский", Description = "Интерфейс на русском." },
            new UiLanguage { Code = "uk", Name = "Українська", Description = "Інтерфейс українською." },
            new UiLanguage { Code = "zh", Name = "中文（简体）", Description = "中文界面。" },
            new UiLanguage { Code = "ar", Name = "العربية", Description = "واجهة بالعربية." },
            new UiLanguage { Code = "ar-PS", Name = "العربية (فلسطين)", Description = "واجهة بالعربية، إعدادات فلسطين." },
            new UiLanguage { Code = "fa", Name = "فارسی", Description = "رابط کاربری به فارسی." }
        };

        /// <summary>
        /// True for the languages written right to left; open windows are mirrored so the
        /// navigation sits on the right where those readers expect it.
        /// </summary>
        public static bool IsRightToLeft =>
            Resolved == "ar" || Resolved == "ar-PS" || Resolved == "fa";

        /// <summary>Fires after the language changed so open windows can be retranslated.</summary>
        public static event EventHandler? Changed;

        /// <summary>The code the user picked; empty means "follow Windows".</summary>
        public static string Requested { get; private set; } = string.Empty;

        /// <summary>The code actually in use ("en", "de", …).</summary>
        public static string Resolved { get; private set; } = "en";

        public static string CurrentName
        {
            get
            {
                UiLanguage? match = Languages.FirstOrDefault(language => language.Code == Requested);
                return match?.Name ?? "Windows language";
            }
        }

        /// <summary>
        /// The language Windows was set to when the process started. Captured before any
        /// override, because the picker itself changes this thread's UI culture.
        /// </summary>
        private static readonly string OsLanguage = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName;

        private static readonly Dictionary<string, Dictionary<string, string>> Tables =
            new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);

        private static readonly ConditionalWeakTable<DependencyObject, Originals> Stored =
            new ConditionalWeakTable<DependencyObject, Originals>();

        private static readonly List<WeakReference<Window>> OpenWindows = new List<WeakReference<Window>>();

        private static bool _hooked;

        static Loc()
        {
            for (int column = 1; column <= BaseCodes.Length; column++)
            {
                Tables[BaseCodes[column - 1]] = BuildTable(Rows, column);
            }

            for (int column = 1; column <= ExtraCodes.Length; column++)
            {
                Tables[ExtraCodes[column - 1]] = BuildTable(ExtraRows, column);
            }

            // Palestinian Arabic is written like the Arabic already listed, so it shares
            // that table and differs only by the locale tag handed to Windows.
            Tables["ar-PS"] = Tables["ar"];
        }

        private static Dictionary<string, string> BuildTable(string[,] rows, int column)
        {
            var table = new Dictionary<string, string>(StringComparer.Ordinal);

            for (int row = 0; row < rows.GetLength(0); row++)
            {
                string translated = rows[row, column];
                if (translated.Length > 0)
                {
                    table[rows[row, 0]] = translated;
                }
            }

            return table;
        }

        // ==================== lifecycle ====================

        public static void Initialize(string? code)
        {
            Requested = code ?? string.Empty;
            Resolved = Resolve(Requested);
            ApplyCulture(Resolved);
            HookWindows();

            Changed?.Invoke(null, EventArgs.Empty);
            RefreshAll();
        }

        private static string Resolve(string code)
        {
            if (code.Length > 0)
            {
                return Normalize(code) ?? "en";
            }

            // No choice made: use the Windows display language when this build speaks it.
            return Normalize(OsLanguage) ?? "en";
        }

        private static string? Normalize(string code)
        {
            string lower = code.Replace('_', '-').ToLowerInvariant();

            if (lower == "en" || lower.StartsWith("en-"))
            {
                return "en";
            }

            if (lower.StartsWith("pt"))
            {
                return "pt-BR";
            }

            // Arabic is matched before the two-letter fallback so "ar-PS" keeps its tag.
            if (lower.StartsWith("ar-ps"))
            {
                return "ar-PS";
            }

            if (lower.StartsWith("ar"))
            {
                return "ar";
            }

            if (lower.StartsWith("zh"))
            {
                return "zh";
            }

            if (lower.StartsWith("fa"))
            {
                return "fa";
            }

            string shortCode = lower.Length > 2 ? lower.Substring(0, 2) : lower;

            return Tables.ContainsKey(shortCode) ? shortCode : null;
        }

        /// <summary>
        /// Sets the UI culture for this process only (so framework-provided strings follow
        /// the choice) without touching number/date formatting or any Windows setting.
        /// </summary>
        private static void ApplyCulture(string code)
        {
            try
            {
                CultureInfo culture = CultureInfo.GetCultureInfo(CultureTag(code));
                CultureInfo.DefaultThreadCurrentUICulture = culture;
                Thread.CurrentThread.CurrentUICulture = culture;
            }
            catch (CultureNotFoundException)
            {
                // An unusual tag is not worth failing startup for.
            }
        }

        /// <summary>Maps our short codes to the culture tags Windows knows.</summary>
        private static string CultureTag(string code)
        {
            switch (code)
            {
                case "zh": return "zh-CN";
                case "fa": return "fa-IR";
                default: return code;
            }
        }

        private static void HookWindows()
        {
            if (_hooked)
            {
                return;
            }

            _hooked = true;

            // Every window and every context menu is translated as it appears, including
            // dialogs that are built in code and menus that live inside item templates.
            EventManager.RegisterClassHandler(
                typeof(Window),
                FrameworkElement.LoadedEvent,
                new RoutedEventHandler((sender, _) =>
                {
                    if (sender is Window window)
                    {
                        Apply(window);
                    }
                }));

            EventManager.RegisterClassHandler(
                typeof(ContextMenu),
                FrameworkElement.LoadedEvent,
                new RoutedEventHandler((sender, _) =>
                {
                    if (sender is ContextMenu menu)
                    {
                        Apply(menu);
                    }
                }));
        }

        // ==================== lookup ====================

        /// <summary>Translates one of the English strings listed in <see cref="Rows"/>.</summary>
        public static string T(string english)
        {
            if (english.Length == 0)
            {
                return english;
            }

            return Tables.TryGetValue(Resolved, out Dictionary<string, string>? table) &&
                   table.TryGetValue(english, out string? translated)
                ? translated
                : english;
        }

        /// <summary>
        /// Translates a sentence that carries numbers, using the same table as <see cref="T"/>.
        /// The English source spells the gaps as {0}, {1}, … so a translation can move them
        /// where its grammar wants them instead of gluing fragments together.
        /// </summary>
        public static string F(string english, params object?[] args)
        {
            string translated = T(english);
            return args.Length == 0
                ? translated
                : string.Format(CultureInfo.CurrentCulture, translated, args);
        }

        // ==================== applying ====================

        public static void Register(Window window)
        {
            if (OpenWindows.Any(entry => entry.TryGetTarget(out Window? open) && ReferenceEquals(open, window)))
            {
                return;
            }

            OpenWindows.Add(new WeakReference<Window>(window));
            window.Closed += (_, _) => Prune();
        }

        private static void Prune()
        {
            OpenWindows.RemoveAll(entry => !entry.TryGetTarget(out _));
        }

        public static void RefreshAll()
        {
            Prune();

            foreach (WeakReference<Window> entry in OpenWindows.ToList())
            {
                if (entry.TryGetTarget(out Window? window) && window.IsLoaded)
                {
                    Apply(window);
                }
            }
        }

        /// <summary>
        /// Retranslates a window's chrome. Only strings the app itself put there are
        /// touched: data-bound text (track titles, album names) and messages that code has
        /// replaced since the window opened are left exactly as they are.
        /// </summary>
        public static void Apply(DependencyObject root)
        {
            try
            {
                if (root is Window window)
                {
                    Register(window);

                    FlowDirection direction = IsRightToLeft ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
                    if (window.FlowDirection != direction)
                    {
                        window.FlowDirection = direction;
                    }
                }

                Walk(root, new HashSet<DependencyObject>());
            }
            catch (InvalidOperationException)
            {
                // A window closing mid-walk is not a reason to interrupt the user.
            }
        }

        private static void Walk(DependencyObject node, HashSet<DependencyObject> seen)
        {
            if (!seen.Add(node))
            {
                return;
            }

            int count = System.Windows.Media.VisualTreeHelper.GetChildrenCount(node);
            for (int i = 0; i < count; i++)
            {
                Walk(System.Windows.Media.VisualTreeHelper.GetChild(node, i), seen);
            }

            // Panels that are collapsed when the window opens have no visual children yet,
            // so the logical tree is what makes their labels translatable as well.
            if (node is FrameworkElement || node is FrameworkContentElement)
            {
                try
                {
                    foreach (object? child in LogicalTreeHelper.GetChildren(node))
                    {
                        if (child is DependencyObject dependencyObject)
                        {
                            Walk(dependencyObject, seen);
                        }
                    }
                }
                catch (InvalidOperationException)
                {
                    // A logical child that is being detached mid-walk can be skipped.
                }
            }

            Visit(node);
        }

        private static void Visit(DependencyObject node)
        {
            Originals store = Stored.GetOrCreateValue(node);

            // A window's caption is not part of the tree walk, so it is translated here.
            // Every window, XAML-defined or built in code, comes through this handler.
            if (node is Window window)
            {
                ApplyString(window, Window.TitleProperty, store, ref store.WindowTitle, ref store.AppliedWindowTitle);
            }

            if (node is TextBlock textBlock)
            {
                ApplyString(textBlock, TextBlock.TextProperty, store, ref store.Text, ref store.AppliedText);
            }

            if (node is MenuItem menuItem)
            {
                ApplyString(menuItem, HeaderedItemsControl.HeaderProperty, store, ref store.Header, ref store.AppliedHeader);
            }
            else if (node is HeaderedContentControl headered)
            {
                ApplyString(headered, HeaderedContentControl.HeaderProperty, store, ref store.Header, ref store.AppliedHeader);
            }

            if (node is ContentControl content)
            {
                ApplyString(content, ContentControl.ContentProperty, store, ref store.Content, ref store.AppliedContent);
            }

            if (node is FrameworkElement element && element.ToolTip is string)
            {
                ApplyString(element, FrameworkElement.ToolTipProperty, store, ref store.ToolTip, ref store.AppliedToolTip);
            }
        }

        private static void ApplyString(
            DependencyObject target,
            DependencyProperty property,
            Originals store,
            ref string? original,
            ref string? applied)
        {
            // Values supplied by a style or template are shared between windows; leaving
            // them alone keeps a per-window translation from leaking into the next window.
            object local = target.ReadLocalValue(property);
            if (local == DependencyProperty.UnsetValue || local is BindingExpression)
            {
                return;
            }

            if (target.GetValue(property) is not string current)
            {
                return;
            }

            original ??= current;

            // Something else wrote to this property since we last translated it: that text
            // is the app's own runtime message, so do not touch it.
            if (current != original && current != applied)
            {
                return;
            }

            string next = T(original);
            applied = next;

            if (!string.Equals(current, next, StringComparison.Ordinal))
            {
                target.SetValue(property, next);
            }
        }

        private sealed class Originals
        {
            public string? Text;
            public string? AppliedText;
            public string? Content;
            public string? AppliedContent;
            public string? Header;
            public string? AppliedHeader;
            public string? ToolTip;
            public string? AppliedToolTip;
            public string? WindowTitle;
            public string? AppliedWindowTitle;
        }

        // ==================== diagnostics ====================

        /// <summary>
        /// Codes whose table has no text for this English string. The A6 check uses it to
        /// prove a new window is translated everywhere instead of falling back to English.
        /// </summary>
        public static List<string> MissingFor(string english)
        {
            return TableCodes.Where(code => !Tables[code].ContainsKey(english)).ToList();
        }

        /// <summary>One line per language: how many strings it covers and what is missing.</summary>
        public static string Report()
        {
            var keys = new List<string>();

            for (int row = 0; row < Rows.GetLength(0); row++)
            {
                if (!keys.Contains(Rows[row, 0]))
                {
                    keys.Add(Rows[row, 0]);
                }
            }

            for (int row = 0; row < ExtraRows.GetLength(0); row++)
            {
                if (!keys.Contains(ExtraRows[row, 0]))
                {
                    keys.Add(ExtraRows[row, 0]);
                }
            }

            var report = new StringBuilder();
            report.AppendLine("languages=" + Languages.Count.ToString(CultureInfo.InvariantCulture) +
                              " keys=" + keys.Count.ToString(CultureInfo.InvariantCulture));

            foreach (string code in TableCodes)
            {
                Dictionary<string, string> table = Tables[code];
                int missing = keys.Count(key => !table.ContainsKey(key));

                report.AppendLine("lang " + code + "=keys " + table.Count.ToString(CultureInfo.InvariantCulture) +
                                  " missing " + missing.ToString(CultureInfo.InvariantCulture) +
                                  " sample '" + table["Library"] + "'");
            }

            return report.ToString().TrimEnd();
        }

        // ==================== the table ====================
        // English source string, Deutsch, Français, Español, Italiano, Português (Brasil).
        // The English column is also the lookup key, so it must match the UI exactly.

        private static readonly string[,] Rows =
        {
            // ---- shell ----
            { "MEDIA PLAYER", "MEDIENWIEDERGABE", "LECTEUR MULTIMÉDIA", "REPRODUCTOR MULTIMEDIA", "LETTORE MULTIMEDIALE", "REPRODUTOR DE MÍDIA" },
            { "Now playing", "Aktuelle Wiedergabe", "Lecture en cours", "Reproduciendo", "In riproduzione", "Reproduzindo agora" },
            { "Library", "Bibliothek", "Bibliothèque", "Biblioteca", "Libreria", "Biblioteca" },
            { "Open files", "Dateien öffnen", "Ouvrir des fichiers", "Abrir archivos", "Apri file", "Abrir arquivos" },
            { "Add folder", "Ordner hinzufügen", "Ajouter un dossier", "Agregar carpeta", "Aggiungi cartella", "Adicionar pasta" },
            { "Open URL", "URL öffnen", "Ouvrir une URL", "Abrir URL", "Apri URL", "Abrir URL" },
            { "Clear list", "Liste leeren", "Vider la liste", "Vaciar lista", "Svuota elenco", "Limpar lista" },
            { "Tools", "Werkzeuge", "Outils", "Herramientas", "Strumenti", "Ferramentas" },
            { "Open in WMP Legacy", "In WMP Legacy öffnen", "Ouvrir dans WMP Legacy", "Abrir en WMP Legacy", "Apri in WMP Legacy", "Abrir no WMP Legacy" },
            { "FM KPAS: simulated FM radio reception (Signal 30 dBµV, Emphasis 75 µs, Stereo, Mix 100 %)", "FM KPAS: simulierte FM-Radioübertragung (Signal 30 dBµV, Präemphase 75 µs, Stereo, Mix 100 %)", "FM KPAS : réception radio FM simulée (Signal 30 dBµV, préaccentuation 75 µs, Stéréo, Mix 100 %)", "FM KPAS: recepción de radio FM simulada (Signal 30 dBµV, Emphasis 75 µs, Estéreo, Mix 100 %)", "FM KPAS: ricezione radio FM simulata (Signal 30 dBµV, Emphasis 75 µs, Stereo, Mix 100 %)", "FM KPAS: recepção de rádio FM simulada (Signal 30 dBµV, Ênfase 75 µs, Estéreo, Mix 100 %)" },
            { "Open media files (Ctrl+O)", "Mediendateien öffnen (Strg+O)", "Ouvrir des fichiers multimédias (Ctrl+O)", "Abrir archivos multimedia (Ctrl+O)", "Apri file multimediali (Ctrl+O)", "Abrir arquivos de mídia (Ctrl+O)" },
            { "Add a whole folder", "Ganzen Ordner hinzufügen", "Ajouter un dossier entier", "Agregar una carpeta completa", "Aggiungi un'intera cartella", "Adicionar uma pasta inteira" },
            { "Open a stream URL (Ctrl+U)", "Stream-URL öffnen (Strg+U)", "Ouvrir une URL de flux (Ctrl+U)", "Abrir una URL de transmisión (Ctrl+U)", "Apri un URL di flusso (Ctrl+U)", "Abrir uma URL de transmissão (Ctrl+U)" },
            { "Clear the playlist", "Wiedergabeliste leeren", "Vider la liste de lecture", "Vaciar la lista de reproducción", "Svuota la playlist", "Limpar a lista de reprodução" },
            { "Metadata, equalizer, auto-organize, duplicates, media sharing", "Metadaten, Equalizer, Auto-Organisieren, Duplikate, Medienfreigabe", "Métadonnées, égaliseur, organisation, doublons, partage", "Metadatos, ecualizador, organización, duplicados, compartir", "Metadati, equalizzatore, organizzazione, duplicati, condivisione", "Metadados, equalizador, organização, duplicatas, compartilhamento" },
            { "Player colour palette (iTunes styles)", "Farbpalette des Players (iTunes-Stile)", "Palette de couleurs du lecteur (styles iTunes)", "Paleta de colores del reproductor (estilos iTunes)", "Palette colori del lettore (stili iTunes)", "Paleta de cores do reprodutor (estilos iTunes)" },
            { "Show this artist's albums", "Alben dieses Interpreten anzeigen", "Afficher les albums de cet artiste", "Ver los álbumes de este artista", "Mostra gli album di questo artista", "Ver os álbuns deste artista" },
            { "Nothing playing", "Keine Wiedergabe", "Aucune lecture", "Nada en reproducción", "Nessuna riproduzione", "Nada tocando" },
            { "Drop audio or video files here, or use Open files.", "Audiodateien oder Videos hierher ziehen oder Dateien öffnen verwenden.", "Déposez des fichiers audio ou vidéo ici, ou utilisez Ouvrir des fichiers.", "Suelta aquí archivos de audio o vídeo, o usa Abrir archivos.", "Trascina qui file audio o video, oppure usa Apri file.", "Arraste arquivos de áudio ou vídeo para cá, ou use Abrir arquivos." },
            { "Starting engine...", "Engine wird gestartet…", "Démarrage du moteur…", "Iniciando el motor…", "Avvio del motore…", "Iniciando o motor…" },
            { "Engine: WASAPI → WaveOut · WMP for video/other", "Engine: WASAPI → WaveOut · WMP für Video/Sonstiges", "Moteur : WASAPI → WaveOut · WMP pour la vidéo/le reste", "Motor: WASAPI → WaveOut · WMP para vídeo y otros", "Motore: WASAPI → WaveOut · WMP per video/altro", "Motor: WASAPI → WaveOut · WMP para vídeo/outros" },
            { "Engine: wmp.dll (Windows Media Player 12)", "Engine: wmp.dll (Windows Media Player 12)", "Moteur : wmp.dll (Windows Media Player 12)", "Motor: wmp.dll (Windows Media Player 12)", "Motore: wmp.dll (Windows Media Player 12)", "Motor: wmp.dll (Windows Media Player 12)" },
            { "Minimize", "Minimieren", "Réduire", "Minimizar", "Riduci a icona", "Minimizar" },
            { "Maximize", "Maximieren", "Agrandir", "Maximizar", "Ingrandisci", "Maximizar" },
            { "Close", "Schließen", "Fermer", "Cerrar", "Chiudi", "Fechar" },

            // ---- transport ----
            { "Shuffle", "Zufallswiedergabe", "Lecture aléatoire", "Aleatorio", "Riproduzione casuale", "Aleatório" },
            { "Stop", "Stopp", "Arrêter", "Detener", "Ferma", "Parar" },
            { "Previous", "Zurück", "Précédent", "Anterior", "Precedente", "Anterior" },
            { "Next", "Weiter", "Suivant", "Siguiente", "Successivo", "Próxima" },
            { "Repeat", "Wiederholen", "Répéter", "Repetir", "Ripeti", "Repetir" },
            { "Play / Pause (Space)", "Wiedergabe / Pause (Leertaste)", "Lecture / Pause (Espace)", "Reproducir / Pausar (Espacio)", "Riproduci / Pausa (Spazio)", "Reproduzir / Pausar (Espaço)" },
            { "Mute (M)", "Stumm (M)", "Muet (M)", "Silenciar (M)", "Muto (M)", "Mudo (M)" },
            { "Fullscreen (F11)", "Vollbild (F11)", "Plein écran (F11)", "Pantalla completa (F11)", "Schermo intero (F11)", "Tela cheia (F11)" },
            { "Press Esc or F11 to exit fullscreen", "Esc oder F11 zum Verlassen des Vollbilds", "Appuyez sur Échap ou F11 pour quitter le plein écran", "Pulsa Esc o F11 para salir de pantalla completa", "Premi Esc o F11 per uscire da schermo intero", "Pressione Esc ou F11 para sair da tela cheia" },
            { "Exit fullscreen", "Vollbild beenden", "Quitter le plein écran", "Salir de pantalla completa", "Esci da schermo intero", "Sair da tela cheia" },
            { "Equalizer and tools", "Equalizer und Werkzeuge", "Égaliseur et outils", "Ecualizador y herramientas", "Equalizzatore e strumenti", "Equalizador e ferramentas" },

            // ---- library ----
            { "LIBRARY", "BIBLIOTHEK", "BIBLIOTHÈQUE", "BIBLIOTECA", "LIBRERIA", "BIBLIOTECA" },
            { "Index another folder in the library", "Weiteren Ordner in die Bibliothek aufnehmen", "Indexer un autre dossier dans la bibliothèque", "Indexar otra carpeta en la biblioteca", "Indicizza un'altra cartella nella libreria", "Indexar outra pasta na biblioteca" },
            { "Manage folders", "Ordner verwalten", "Gérer les dossiers", "Administrar carpetas", "Gestisci cartelle", "Gerenciar pastas" },
            { "See and change which folders the library indexes", "Anzeigen und ändern, welche Ordner indexiert werden", "Voir et modifier les dossiers indexés", "Ver y cambiar las carpetas indexadas", "Vedi e modifica le cartelle indicizzate", "Ver e alterar quais pastas são indexadas" },
            { "Rebuild library", "Bibliothek neu aufbauen", "Reconstruire", "Reconstruir", "Ricostruisci libreria", "Reconstruir" },
            { "Re-read every file in the library folders", "Alle Dateien in den Bibliotheksordnern neu einlesen", "Relire tous les fichiers des dossiers indexés", "Volver a leer todos los archivos de las carpetas", "Rileggi tutti i file delle cartelle della libreria", "Releia todos os arquivos das pastas da biblioteca" },
            { "Share reel", "Reel teilen", "Partager un reel", "Compartir reel", "Condividi reel", "Compartilhar reel" },
            { "Share a reel", "Ein Reel teilen", "Partager un reel", "Compartir un reel", "Condividi un reel", "Compartilhar um reel" },
            { "Record this library as a portrait video you can share", "Bibliothek als teilbares Hochformatvideo aufnehmen", "Enregistrer la bibliothèque en vidéo verticale à partager", "Grabar la biblioteca como vídeo vertical para compartir", "Registra la libreria come video verticale da condividere", "Gravar a biblioteca como vídeo vertical para compartilhar" },
            { "Portrait 1440 × 2560 video, panned from top to bottom, with no audio.", "Hochformat 1440 × 2560, von oben nach unten, ohne Ton.", "Vidéo verticale 1440 × 2560, du haut vers le bas, sans son.", "Vídeo vertical 1440 × 2560, de arriba abajo, sin audio.", "Video verticale 1440 × 2560, dall'alto verso il basso, senza audio.", "Vídeo vertical 1440 × 2560, de cima para baixo, sem áudio." },
            { "What to show", "Was zeigen", "Quoi afficher", "Qué mostrar", "Cosa mostrare", "O que mostrar" },
            { "Length", "Länge", "Durée", "Duración", "Durata", "Duração" },
            { "Save to", "Speichern unter", "Enregistrer dans", "Guardar en", "Salva in", "Salvar em" },
            { "Choose…", "Auswählen…", "Choisir…", "Elegir…", "Scegli…", "Escolher…" },
            { "Create reel", "Reel erstellen", "Créer le reel", "Crear reel", "Crea reel", "Criar reel" },
            { "Recording reel…", "Reel wird aufgenommen…", "Enregistrement du reel…", "Grabando el reel…", "Registrazione del reel…", "Gravando o reel…" },
            { "Reel saved:", "Reel gespeichert:", "Reel enregistré :", "Reel guardado:", "Reel salvato:", "Reel salvo:" },
            { "The reel could not be recorded. Details:", "Das Reel konnte nicht aufgenommen werden. Details:", "Le reel n'a pas pu être enregistré. Détails :", "No se pudo grabar el reel. Detalles:", "Non è stato possibile registrare il reel. Dettagli:", "Não foi possível gravar o reel. Detalhes:" },
            { "Search", "Suchen", "Rechercher", "Buscar", "Cerca", "Pesquisar" },
            { "Clear search and show the whole library", "Suche löschen und die ganze Bibliothek zeigen", "Effacer la recherche et afficher toute la bibliothèque", "Borrar la búsqueda y mostrar toda la biblioteca", "Cancella la ricerca e mostra tutta la libreria", "Limpar a pesquisa e mostrar a biblioteca inteira" },
            { "All tracks", "Alle Titel", "Tous les titres", "Todas las pistas", "Tutti i brani", "Todas as faixas" },
            { "Show only one saved collection", "Nur eine gespeicherte Sammlung zeigen", "Afficher une seule collection enregistrée", "Mostrar solo una colección guardada", "Mostra una sola raccolta salvata", "Mostrar apenas uma coleção salva" },
            { "Details", "Details", "Détails", "Detalles", "Dettagli", "Detalhes" },
            { "Tiles", "Kacheln", "Vignettes", "Mosaicos", "Riquadri", "Blocos" },
            { "Show albums and artists as columns", "Alben und Interpreten als Spalten zeigen", "Afficher albums et artistes en colonnes", "Mostrar álbumes y artistas en columnas", "Mostra album e artisti in colonne", "Mostrar álbuns e artistas em colunas" },
            { "Show albums and artists as covers", "Alben und Interpreten als Cover zeigen", "Afficher albums et artistes en pochettes", "Mostrar álbumes y artistas como carátulas", "Mostra album e artisti come copertine", "Mostrar álbuns e artistas como capas" },
            { "Play all", "Alle abspielen", "Tout lire", "Reproducir todo", "Riproduci tutto", "Tocar tudo" },
            { "Play everything listed", "Alles in der Liste abspielen", "Lire tout ce qui est affiché", "Reproducir todo lo listado", "Riproduci tutto l'elenco", "Reproduzir tudo o que está listado" },
            { "Add to list", "Zur Liste", "Vers la liste", "A la lista", "All'elenco", "À lista" },
            { "Songs", "Titel", "Titres", "Pistas", "Brani", "Faixas" },
            { "Artists", "Interpreten", "Artistes", "Artistas", "Artisti", "Artistas" },
            { "Albums", "Alben", "Albums", "Álbumes", "Album", "Álbuns" },
            { "Tracks", "Titel", "Titres", "Pistas", "Brani", "Faixas" },
            { "Size", "Größe", "Taille", "Tamaño", "Dimensione", "Tamanho" },
            { "Sample rate", "Abtastrate", "Fréquence d'échantillonnage", "Frecuencia de muestreo", "Frequenza di campionamento", "Taxa de amostragem" },
            { "Bits", "Bit", "Bits", "Bits", "Bit", "Bits" },
            { "Channels", "Kanäle", "Canaux", "Canales", "Canali", "Canais" },
            { "Genres", "Genres", "Genres", "Géneros", "Generi", "Gêneros" },
            { "Various artists", "Verschiedene Interpreten", "Artistes variés", "Varios artistas", "Artisti vari", "Vários artistas" },
            { "Recently added", "Zuletzt hinzugefügt", "Ajouts récents", "Recientes", "Aggiunti di recente", "Recentes" },
            { "Most played", "Meistgespielt", "Les plus écoutés", "Más escuchadas", "Più riprodotti", "Mais escutadas" },
            { "Rip", "Rippen", "Extraire", "Extraer", "Estrai", "Extrair" },
            { "Burn", "Brennen", "Graver", "Grabar", "Masterizza", "Gravar" },
            { "Sync", "Synchronisieren", "Synchroniser", "Sincronizar", "Sincronizza", "Sincronizar" },
            { "Add the selection to the playlist", "Auswahl zur Wiedergabeliste hinzufügen", "Ajouter la sélection à la liste de lecture", "Añadir la selección a la lista", "Aggiungi la selezione alla playlist", "Adicionar a seleção à lista de reprodução" },
            { "Title", "Titel", "Titre", "Título", "Titolo", "Título" },
            { "Artist", "Interpret", "Artiste", "Artista", "Artista", "Artista" },
            { "Album", "Album", "Album", "Álbum", "Album", "Álbum" },
            { "Time", "Zeit", "Durée", "Duración", "Durata", "Duração" },
            { "Rating", "Bewertung", "Note", "Valoración", "Valutazione", "Avaliação" },
            { "No tracks indexed yet.", "Noch keine Titel indexiert.", "Aucun titre indexé pour l'instant.", "Aún no hay pistas indexadas.", "Nessun brano indicizzato.", "Nenhuma faixa indexada ainda." },
            { "Indexing library...", "Bibliothek wird indexiert…", "Indexation de la bibliothèque…", "Indexando la biblioteca…", "Indicizzazione della libreria…", "Indexando a biblioteca…" },
            { "Back", "Zurück", "Retour", "Atrás", "Indietro", "Voltar" },

            // ---- playlist ----
            { "PLAYLIST", "WIEDERGABELISTE", "LISTE DE LECTURE", "LISTA DE REPRODUCCIÓN", "PLAYLIST", "LISTA DE REPRODUÇÃO" },
            { "Add", "Hinzufügen", "Ajouter", "Añadir", "Aggiungi", "Adicionar" },
            { "Add files", "Dateien hinzufügen", "Ajouter des fichiers", "Añadir archivos", "Aggiungi file", "Adicionar arquivos" },
            { "Remove", "Entfernen", "Retirer", "Quitar", "Rimuovi", "Remover" },
            { "Remove selected (Del)", "Auswahl entfernen (Entf)", "Retirer la sélection (Suppr)", "Quitar la selección (Supr)", "Rimuovi la selezione (Canc)", "Remover a seleção (Del)" },
            { "Save", "Speichern", "Enregistrer", "Guardar", "Salva", "Salvar" },
            { "Save this list as an M3U or WPL playlist", "Diese Liste als M3U- oder WPL-Liste speichern", "Enregistrer cette liste en M3U ou WPL", "Guardar esta lista como M3U o WPL", "Salva questo elenco come M3U o WPL", "Salvar esta lista como M3U ou WPL" },
            { "Load", "Laden", "Charger", "Cargar", "Carica", "Carregar" },
            { "Load an M3U / M3U8 / WPL playlist", "M3U- / M3U8- / WPL-Liste laden", "Charger une liste M3U / M3U8 / WPL", "Cargar una lista M3U / M3U8 / WPL", "Carica una playlist M3U / M3U8 / WPL", "Carregar uma lista M3U / M3U8 / WPL" },

            // ---- row menu ----
            { "Play", "Abspielen", "Lire", "Reproducir", "Riproduci", "Reproduzir" },
            { "Add to playlist", "Zur Wiedergabeliste", "Ajouter à la liste de lecture", "Añadir a la lista de reproducción", "Aggiungi alla playlist", "Adicionar à lista de reprodução" },
            { "Play next", "Als Nächstes", "Lire ensuite", "Reproducir a continuación", "Riproduci dopo", "Tocar em seguida" },
            { "Add to queue", "Zur Warteschlange", "Ajouter à la file", "Añadir a la cola", "Aggiungi alla coda", "Adicionar à fila" },
            { "Move up", "Nach oben", "Monter", "Subir", "Sposta su", "Mover para cima" },
            { "Move down", "Nach unten", "Descendre", "Bajar", "Sposta giù", "Mover para baixo" },
            { "Move up (Alt+Up)", "Nach oben (Alt+Auf)", "Monter (Alt+Haut)", "Subir (Alt+Arriba)", "Sposta su (Alt+Su)", "Mover para cima (Alt+Cima)" },
            { "Move down (Alt+Down)", "Nach unten (Alt+Ab)", "Descendre (Alt+Bas)", "Bajar (Alt+Abajo)", "Sposta giù (Alt+Giù)", "Mover para baixo (Alt+Baixo)" },
            { "5 stars", "5 Sterne", "5 étoiles", "5 estrellas", "5 stelle", "5 estrelas" },
            { "4 stars", "4 Sterne", "4 étoiles", "4 estrellas", "4 stelle", "4 estrelas" },
            { "3 stars", "3 Sterne", "3 étoiles", "3 estrellas", "3 stelle", "3 estrelas" },
            { "2 stars", "2 Sterne", "2 étoiles", "2 estrellas", "2 stelle", "2 estrelas" },
            { "1 star", "1 Stern", "1 étoile", "1 estrella", "1 stella", "1 estrela" },
            { "No rating", "Keine Bewertung", "Sans note", "Sin valoración", "Nessuna valutazione", "Sem avaliação" },
            { "Open folder location", "Ordnerspeicherort öffnen", "Ouvrir l'emplacement du dossier", "Abrir ubicación de la carpeta", "Apri percorso cartella", "Abrir local da pasta" },
            { "Copy folder path", "Ordnerpfad kopieren", "Copier le chemin du dossier", "Copiar ruta de la carpeta", "Copia percorso cartella", "Copiar caminho da pasta" },
            { "Copy file path", "Dateipfad kopieren", "Copier le chemin du fichier", "Copiar ruta del archivo", "Copia percorso file", "Copiar caminho do arquivo" },
            { "Properties", "Eigenschaften", "Propriétés", "Propiedades", "Proprietà", "Propriedades" },
            { "Remove from list", "Aus Liste entfernen", "Retirer de la liste", "Quitar de la lista", "Rimuovi dall'elenco", "Remover da lista" },
            { "Open file location", "Dateispeicherort öffnen", "Ouvrir l'emplacement du fichier", "Abrir ubicación del archivo", "Apri percorso file", "Abrir local do arquivo" },

            // ---- tools window ----
            { "TOOLS", "WERKZEUGE", "OUTILS", "HERRAMIENTAS", "STRUMENTI", "FERRAMENTAS" },
            { "METADATA · DSP · LIBRARY", "METADATEN · DSP · BIBLIOTHEK", "MÉTADONNÉES · DSP · BIBLIOTHÈQUE", "METADATOS · DSP · BIBLIOTECA", "METADATI · DSP · LIBRERIA", "METADADOS · DSP · BIBLIOTECA" },
            { "Tag & metadata", "Tags & Metadaten", "Balises et métadonnées", "Etiquetas y metadatos", "Tag e metadati", "Tags e metadados" },
            { "Equalizer", "Equalizer", "Égaliseur", "Ecualizador", "Equalizzatore", "Equalizador" },
            { "Auto-organize", "Automatisch organisieren", "Organisation automatique", "Organizar automáticamente", "Organizzazione automatica", "Organizar automaticamente" },
            { "Duplicates", "Duplikate", "Doublons", "Duplicados", "Duplicati", "Duplicatas" },
            { "Volume leveling", "Lautstärkeanpassung", "Homogénéisation du volume", "Nivelación de volumen", "Livellamento del volume", "Nivelamento de volume" },
            { "Missing files", "Fehlende Dateien", "Fichiers manquants", "Archivos faltantes", "File mancanti", "Arquivos ausentes" },
            { "Collections", "Sammlungen", "Collections", "Colecciones", "Raccolte", "Coleções" },
            { "Media sharing", "Medienfreigabe", "Partage de médias", "Uso compartido multimedia", "Condivisione file multimediali", "Compartilhamento de mídia" },
            { "CD metadata (freedb)", "CD-Metadaten (freedb)", "Métadonnées CD (freedb)", "Metadatos de CD (freedb)", "Metadati CD (freedb)", "Metadados de CD (freedb)" },
            { "Settings", "Einstellungen", "Paramètres", "Configuración", "Impostazioni", "Configurações" },
            { "Tags, artwork and metadata sources", "Tags, Cover und Metadatenquellen", "Balises, pochettes et sources de métadonnées", "Etiquetas, carátulas y fuentes de metadatos", "Tag, copertine e fonti di metadati", "Tags, capas e fontes de metadados" },
            { "No file selected", "Keine Datei ausgewählt", "Aucun fichier sélectionné", "Ningún archivo seleccionado", "Nessun file selezionato", "Nenhum arquivo selecionado" },
            { "Use playing track", "Laufenden Titel verwenden", "Utiliser le titre en lecture", "Usar la pista en reproducción", "Usa il brano in riproduzione", "Usar a faixa em reprodução" },
            { "Browse file…", "Datei wählen…", "Choisir un fichier…", "Elegir archivo…", "Scegli file…", "Escolher arquivo…" },
            { "FIELDS", "FELDER", "CHAMPS", "CAMPOS", "CAMPI", "CAMPOS" },
            { "Album artist", "Album-Interpret", "Artiste de l'album", "Artista del álbum", "Artista dell'album", "Artista do álbum" },
            { "Genre", "Genre", "Genre", "Género", "Genere", "Gênero" },
            { "Year", "Jahr", "Année", "Año", "Anno", "Ano" },
            { "Track", "Titelnummer", "Piste", "Pista", "Brano", "Faixa" },
            { "Disc", "Disc", "Disque", "Disco", "Disco", "Disco" },
            { "Save cover as Folder.jpg", "Cover als Folder.jpg speichern", "Enregistrer la pochette en Folder.jpg", "Guardar carátula como Folder.jpg", "Salva copertina come Folder.jpg", "Salvar capa como Folder.jpg" },
            { "Write tags", "Tags schreiben", "Écrire les balises", "Escribir etiquetas", "Scrivi tag", "Gravar tags" },
            { "Reload", "Neu laden", "Recharger", "Recargar", "Ricarica", "Recarregar" },
            { "Search metadata", "Metadaten suchen", "Rechercher des métadonnées", "Buscar metadatos", "Cerca metadati", "Pesquisar metadados" },
            { "SOURCES", "QUELLEN", "SOURCES", "FUENTES", "FONTI", "FONTES" },
            { "PRESETS", "VOREINSTELLUNGEN", "PRÉRÉGLAGES", "PREAJUSTES", "PREIMPOSTAZIONI", "PREDEFINIÇÕES" },
            { "Enable equalizer", "Equalizer aktivieren", "Activer l'égaliseur", "Activar ecualizador", "Attiva equalizzatore", "Ativar equalizador" },
            { "Save current as preset", "Aktuelle Einstellung speichern", "Enregistrer comme préréglage", "Guardar como preajuste", "Salva come preimpostazione", "Salvar como predefinição" },
            { "Reset to flat", "Auf neutral zurücksetzen", "Réinitialiser à plat", "Restablecer a plano", "Ripristina piatto", "Restaurar para plano" },
            { "Preamp", "Vorverstärker", "Préampli", "Preamplificador", "Preamplificatore", "Pré-amplificador" },

            // ---- settings ----
            { "Playback engine, providers, visualisations and library defaults.", "Wiedergabe-Engine, Anbieter, Visualisierungen und Bibliotheksvorgaben.", "Moteur de lecture, fournisseurs, visualisations et réglages de bibliothèque.", "Motor de reproducción, proveedores, visualizaciones y valores de biblioteca.", "Motore di riproduzione, fornitori, visualizzazioni e impostazioni della libreria.", "Motor de reprodução, provedores, visualizações e padrões da biblioteca." },
            { "APPEARANCE", "DARSTELLUNG", "APPARENCE", "APARIENCIA", "ASPETTO", "APARÊNCIA" },
            { "Player palette", "Spielerpalette", "Palette du lecteur", "Paleta del reproductor", "Palette del lettore", "Paleta do reprodutor" },
            { "Switches instantly and is remembered. Also available from the palette button in the title bar.", "Wechselt sofort und wird gemerkt. Auch über die Palettenschaltfläche in der Titelleiste.", "Change immédiatement et reste enregistré. Aussi accessible depuis le bouton de palette.", "Cambia al instante y se recuerda. También desde el botón de paleta.", "Cambia subito e viene ricordata. Anche dal pulsante palette nella barra del titolo.", "Muda na hora e fica salvo. Também pelo botão de paleta na barra de título." },
            { "LANGUAGE", "SPRACHE", "LANGUE", "IDIOMA", "LINGUA", "IDIOMA" },
            { "Interface language", "Sprache der Oberfläche", "Langue de l'interface", "Idioma de la interfaz", "Lingua dell'interfaccia", "Idioma da interface" },
            { "Applies instantly and is remembered. Only this app changes: the Windows language stays as it is.", "Gilt sofort und wird gemerkt. Nur diese App ändert sich: Die Windows-Sprache bleibt.", "S'applique immédiatement et reste enregistré. Seule cette application change ; la langue de Windows reste inchangée.", "Se aplica al instante y se recuerda. Solo cambia esta aplicación; el idioma de Windows no.", "Si applica subito e viene ricordata. Cambia solo questa app: la lingua di Windows resta com'è.", "Aplica na hora e fica salvo. Só este aplicativo muda: o idioma do Windows continua igual." },
            { "PLAYBACK", "WIEDERGABE", "LECTURE", "REPRODUCCIÓN", "RIPRODUZIONE", "REPRODUÇÃO" },
            { "Native audio engine (enables the equalizer and waveform view)", "Nativer Audio-Engine (aktiviert Equalizer und Wellenformansicht)", "Moteur audio natif (active l'égaliseur et la forme d'onde)", "Motor de audio nativo (activa el ecualizador y la forma de onda)", "Motore audio nativo (attiva equalizzatore e forma d'onda)", "Motor de áudio nativo (ativa o equalizador e a forma de onda)" },
            { "Auto-DJ: continue with a similar track from the library", "Auto-DJ: mit einem ähnlichen Titel aus der Bibliothek fortfahren", "Auto-DJ : continuer avec un titre similaire", "Auto-DJ: continuar con una pista similar", "Auto-DJ: continua con un brano simile", "Auto-DJ: continuar com uma faixa parecida" },
            { "Party mode: lock playlist editing", "Party-Modus: Bearbeiten der Wiedergabeliste sperren", "Mode soirée : verrouiller la modification de la liste", "Modo fiesta: bloquear la edición de la lista", "Modalità festa: blocca la modifica della playlist", "Modo festa: bloquear a edição da lista" },
            { "Volume leveling (measured gain per track)", "Lautstärkeanpassung (gemessene Verstärkung pro Titel)", "Homogénéisation du volume (gain mesuré par titre)", "Nivelación de volumen (ganancia medida por pista)", "Livellamento del volume (guadagno misurato per brano)", "Nivelamento de volume (ganho medido por faixa)" },
            { "Save downloaded cover art as Folder.jpg", "Heruntergeladenes Cover als Folder.jpg speichern", "Enregistrer la pochette téléchargée en Folder.jpg", "Guardar la carátula descargada como Folder.jpg", "Salva la copertina scaricata come Folder.jpg", "Salvar a capa baixada como Folder.jpg" },
            { "SLEEP TIMER", "SLEEP-TIMER", "MINUTEUR", "TEMPORIZADOR", "TIMER DI SPEGNIMENTO", "TEMPORIZADOR" },
            { "minutes", "Minuten", "minutes", "minutos", "minuti", "minutos" },
            { "Start", "Starten", "Démarrer", "Iniciar", "Avvia", "Iniciar" },
            { "Cancel", "Abbrechen", "Annuler", "Cancelar", "Annulla", "Cancelar" },
            { "METADATA", "METADATEN", "MÉTADONNÉES", "METADATOS", "METADATI", "METADADOS" },
            { "Discogs personal token", "Persönliches Discogs-Token", "Jeton personnel Discogs", "Token personal de Discogs", "Token personale Discogs", "Token pessoal do Discogs" },
            { "AcoustID application key", "AcoustID-Anwendungsschlüssel", "Clé d'application AcoustID", "Clave de aplicación AcoustID", "Chiave applicazione AcoustID", "Chave de aplicação AcoustID" },
            { "WMP VISUALISATION", "WMP-VISUALISIERUNG", "VISUALISATION WMP", "VISUALIZACIÓN DE WMP", "VISUALIZZAZIONE WMP", "VISUALIZAÇÃO DO WMP" },
            { "Effect", "Effekt", "Effet", "Efecto", "Effetto", "Efeito" },
            { "Preset", "Voreinstellung", "Préréglage", "Preajuste", "Preimpostazione", "Predefinição" },
            { "Apply visualisation", "Visualisierung anwenden", "Appliquer la visualisation", "Aplicar visualización", "Applica visualizzazione", "Aplicar visualização" },
            { "LIBRARY REPORTS", "BIBLIOTHEKSBERICHTE", "RAPPORTS DE BIBLIOTHÈQUE", "INFORMES DE BIBLIOTECA", "REPORT LIBRERIA", "RELATÓRIOS DA BIBLIOTECA" },
            { "Export CSV…", "CSV exportieren…", "Exporter en CSV…", "Exportar CSV…", "Esporta CSV…", "Exportar CSV…" },
            { "Export HTML…", "HTML exportieren…", "Exporter en HTML…", "Exportar HTML…", "Esporta HTML…", "Exportar HTML…" },
            { "Save settings", "Einstellungen speichern", "Enregistrer les paramètres", "Guardar configuración", "Salva impostazioni", "Salvar configurações" },

            // ---- share and disc panels ----
            { "Media sharing (DLNA)", "Medienfreigabe (DLNA)", "Partage de médias (DLNA)", "Uso compartido multimedia (DLNA)", "Condivisione file multimediali (DLNA)", "Compartilhamento de mídia (DLNA)" },
            { "Refresh status", "Status aktualisieren", "Actualiser l'état", "Actualizar estado", "Aggiorna stato", "Atualizar status" },
            { "Start sharing service", "Freigabedienst starten", "Démarrer le service de partage", "Iniciar servicio de uso compartido", "Avvia servizio di condivisione", "Iniciar serviço de compartilhamento" },
            { "ABOUT THIS FEATURE", "ÜBER DIESE FUNKTION", "À PROPOS DE CETTE FONCTION", "SOBRE ESTA FUNCIÓN", "INFORMAZIONI SULLA FUNZIONE", "SOBRE ESTE RECURSO" },
            { "CD metadata from GNUDB / freedb", "CD-Metadaten von GNUDB / freedb", "Métadonnées CD de GNUDB / freedb", "Metadatos de CD de GNUDB / freedb", "Metadati CD da GNUDB / freedb", "Metadados de CD do GNUDB / freedb" },
            { "DISC ID (8 HEX)", "DISC-ID (8 HEX)", "ID DU DISQUE (8 HEX)", "ID DEL DISCO (8 HEX)", "ID DISCO (8 HEX)", "ID DO DISCO (8 HEX)" },
            { "CATEGORY", "KATEGORIE", "CATÉGORIE", "CATEGORÍA", "CATEGORIA", "CATEGORIA" },
            { "Look up", "Suchen", "Rechercher", "Buscar", "Cerca", "Buscar" },

            // ---- tag assistant and the album AI window ----
            { "Tag assistant", "Tag-Assistent", "Assistant de balises", "Asistente de etiquetas", "Assistente tag", "Assistente de tags" },
            { "Tag assistant (local)", "Tag-Assistent (lokal)", "Assistant de balises (local)", "Asistente de etiquetas (local)", "Assistente tag (locale)", "Assistente de tags (local)" },
            { "Built from your own library and file names only. No server is asked, no source is forced on you: each row says why it was suggested, and nothing is written until you tick it and press Apply.", "Nur aus deiner eigenen Bibliothek und den Dateinamen erstellt. Kein Server wird gefragt, keine Quelle aufgezwungen: Jede Zeile sagt, warum sie vorgeschlagen wurde, und nichts wird geschrieben, bis du sie ankreuzt und auf Anwenden drückst.", "Construit uniquement à partir de votre bibliothèque et des noms de fichiers. Aucun serveur n'est interrogé, aucune source ne vous est imposée : chaque ligne explique pourquoi elle a été proposée, et rien n'est écrit tant que vous ne cochez pas et ne cliquez pas sur Appliquer.", "Hecho solo con tu biblioteca y los nombres de archivo. No se consulta ningún servidor ni se impone ninguna fuente: cada fila explica por qué se sugirió, y nada se escribe hasta que la marques y pulses Aplicar.", "Costruito solo dalla tua libreria e dai nomi dei file. Nessun server viene interrogato, nessuna fonte imposta: ogni riga dice perché è stata suggerita e nulla viene scritto finché non la spunti e premi Applica.", "Feito só com a sua biblioteca e os nomes dos arquivos. Nenhum servidor é consultado, nenhuma fonte é imposta: cada linha diz por que foi sugerida, e nada é gravado até você marcá-la e clicar em Aplicar." },
            { "Analyze library", "Bibliothek analysieren", "Analyser la bibliothèque", "Analizar biblioteca", "Analizza libreria", "Analisar biblioteca" },
            { "Apply selected", "Auswahl anwenden", "Appliquer la sélection", "Aplicar selección", "Applica selezione", "Aplicar seleção" },
            { "Take an album to your AI…", "Album an deine KI geben…", "Envoyer un album à votre IA…", "Llevar un álbum a tu IA…", "Porta un album alla tua IA…", "Levar um álbum para a sua IA…" },
            { "All", "Alle", "Tout", "Todos", "Tutti", "Todos" },
            { "None", "Keine", "Aucun", "Ninguno", "Nessuno", "Nenhum" },
            { "Windows is blocking this app from saving tags in your music folders (Controlled folder access). Allow it once and Apply works.", "Windows blockiert, dass diese App Tags in deinen Musikordnern speichert (Überwachter Ordnerzugriff). Erlaube es einmal, dann funktioniert Anwenden.", "Windows empêche cette application d'enregistrer des balises dans vos dossiers de musique (Accès contrôlé aux dossiers). Autorisez-le une fois et Appliquer fonctionnera.", "Windows está bloqueando que esta aplicación guarde etiquetas en tus carpetas de música (Acceso controlado a carpetas). Permítelo una vez y Aplicar funcionará.", "Windows sta impedendo a questa app di salvare i tag nelle tue cartelle musicali (Accesso controllato alle cartelle). Consentilo una volta e Applica funzionerà.", "O Windows está bloqueando este app de gravar tags nas suas pastas de música (Acesso controlado a pastas). Permita uma vez e Aplicar funcionará." },
            { "Allow this app", "Diese App zulassen", "Autoriser cette application", "Permitir esta aplicación", "Consenti questa app", "Permitir este app" },
            { "Windows Security", "Windows-Sicherheit", "Sécurité Windows", "Seguridad de Windows", "Sicurezza di Windows", "Segurança do Windows" },
            { "Offline. Nothing is applied without your tick, and no cover file is written from here.", "Offline. Nichts wird ohne dein Häkchen angewendet, und von hier wird keine Cover-Datei geschrieben.", "Hors ligne. Rien n'est appliqué sans votre coche, et aucune image de pochette n'est écrite depuis ici.", "Sin conexión. Nada se aplica sin tu marca, y desde aquí no se escribe ningún archivo de carátula.", "Offline. Nulla viene applicato senza la tua spunta e da qui non viene scritto alcun file di copertina.", "Offline. Nada é aplicado sem a sua marcação, e nenhum arquivo de capa é gravado aqui." },
            { "Take this album to your AI", "Dieses Album an deine KI geben", "Envoyez cet album à votre IA", "Lleva este álbum a tu IA", "Porta questo album alla tua IA", "Leve este álbum para a sua IA" },
            { "TAKE THIS ALBUM TO YOUR AI", "DIESES ALBUM AN DEINE KI GEBEN", "ENVOYEZ CET ALBUM À VOTRE IA", "LLEVA ESTE ÁLBUM A TU IA", "PORTA QUESTO ALBUM ALLA TUA IA", "LEVE ESTE ÁLBUM PARA A SUA IA" },
            { "Nothing leaves this machine on its own. Copy the prompt into the AI you already use —free or paid, or the one on this PC— and paste its answer back. The app only reads the JSON and turns it into review rows.", "Nichts verlässt diesen Rechner von selbst. Kopiere den Prompt in die KI, die du schon nutzt — kostenlos oder bezahlt, oder die auf diesem PC — und füge ihre Antwort hier ein. Die App liest nur das JSON und macht daraus Prüfzeilen.", "Rien ne quitte cette machine de lui-même. Copiez le prompt dans l'IA que vous utilisez déjà — gratuite ou payante, ou celle de ce PC — et collez sa réponse ici. L'application ne lit que le JSON et le transforme en lignes à vérifier.", "Nada sale de este equipo por su cuenta. Copia el prompt en la IA que ya uses —gratuita o de pago, o la de este PC— y pega su respuesta aquí. La app solo lee el JSON y lo convierte en filas para revisar.", "Niente esce da questo computer da solo. Copia il prompt nell'IA che usi già — gratuita o a pagamento, o quella su questo PC — e incolla qui la risposta. L'app legge solo il JSON e lo trasforma in righe da verificare.", "Nada sai deste computador sozinho. Copie o prompt para a IA que você já usa — grátis ou paga, ou a deste PC — e cole a resposta aqui. O app só lê o JSON e o transforma em linhas para revisão." },
            { "1 · PROMPT", "1 · PROMPT", "1 · PROMPT", "1 · PROMPT", "1 · PROMPT", "1 · PROMPT" },
            { "Ask local AI", "Lokale KI fragen", "Interroger l'IA locale", "Preguntar a la IA local", "Chiedi all'IA locale", "Perguntar à IA local" },
            { "Runs the .gguf model in the models folder on this PC. No network, no key.", "Führt das .gguf-Modell im models-Ordner auf diesem PC aus. Kein Netzwerk, kein Schlüssel.", "Exécute le modèle .gguf du dossier models de ce PC. Sans réseau, sans clé.", "Ejecuta el modelo .gguf de la carpeta models de este PC. Sin red y sin clave.", "Esegue il modello .gguf nella cartella models di questo PC. Nessuna rete, nessuna chiave.", "Executa o modelo .gguf na pasta models deste PC. Sem rede, sem chave." },
            { "Ask my AI", "Meine KI fragen", "Interroger mon IA", "Preguntar a mi IA", "Chiedi alla mia IA", "Perguntar à minha IA" },
            { "Copy prompt", "Prompt kopieren", "Copier le prompt", "Copiar prompt", "Copia prompt", "Copiar prompt" },
            { "2 · ANSWER", "2 · ANTWORT", "2 · RÉPONSE", "2 · RESPUESTA", "2 · RISPOSTA", "2 · RESPOSTA" },
            { "Check answer", "Antwort prüfen", "Vérifier la réponse", "Comprobar respuesta", "Verifica risposta", "Conferir resposta" },
            { "Add to review list", "Zur Prüfliste", "Ajouter à la liste de vérification", "Añadir a la lista de revisión", "Aggiungi alla lista di verifica", "Adicionar à lista de revisão" },
            { "MY AI ENDPOINT (optional, OpenAI-compatible; leave it empty to only copy and paste)", "MEIN KI-ENDPUNKT (optional, OpenAI-kompatibel; leer lassen, um nur zu kopieren und einzufügen)", "MON POINT DE TERMINAISON IA (facultatif, compatible OpenAI ; laissez vide pour seulement copier et coller)", "MI ENDPOINT DE IA (opcional, compatible con OpenAI; déjalo vacío para solo copiar y pegar)", "IL MIO ENDPOINT IA (facoltativo, compatibile OpenAI; lascialo vuoto per copiare e incollare soltanto)", "MEU ENDPOINT DE IA (opcional, compatível com OpenAI; deixe vazio para apenas copiar e colar)" },
            { "POST URL, for example https://opencode.ai/zen/v1/chat/completions", "POST-URL, zum Beispiel https://opencode.ai/zen/v1/chat/completions", "URL POST, par exemple https://opencode.ai/zen/v1/chat/completions", "URL POST, por ejemplo https://opencode.ai/zen/v1/chat/completions", "URL POST, per esempio https://opencode.ai/zen/v1/chat/completions", "URL POST, por exemplo https://opencode.ai/zen/v1/chat/completions" },
            { "Model id the endpoint expects", "Modell-ID, die der Endpunkt erwartet", "Id du modèle attendu par le point de terminaison", "Id del modelo que espera el endpoint", "Id del modello atteso dall'endpoint", "Id do modelo que o endpoint espera" },
            { "Bearer key; leave empty if the endpoint does not need one", "Bearer-Schlüssel; leer lassen, wenn der Endpunkt keinen braucht", "Clé Bearer ; laissez vide si le point de terminaison n'en a pas besoin", "Clave Bearer; déjala vacía si el endpoint no la necesita", "Chiave Bearer; lasciala vuota se l'endpoint non la richiede", "Chave Bearer; deixe vazia se o endpoint não precisar" },

            // ---- rip / burn / sync panels ----
            { "Rip a CD", "CD rippen", "Extraire un CD", "Extraer un CD", "Estrai un CD", "Extrair um CD" },
            { "Ripping needs the disc session and encoder that live in the full-mode player. The embedded playback engine does not expose a rip interface, so this build hands the job to Windows Media Player Legacy instead of pretending to do it.", "Zum Rippen sind die Disc-Sitzung und der Encoder des Vollmodus-Players nötig. Die eingebettete Wiedergabe-Engine bietet keine Rip-Schnittstelle, deshalb übergibt diese Version die Aufgabe an Windows Media Player Legacy, statt es nur vorzugeben.", "L'extraction a besoin de la session du disque et de l'encodeur du lecteur en mode complet. Le moteur de lecture intégré n'expose pas d'interface d'extraction : cette version confie donc la tâche à Windows Media Player Legacy au lieu de faire semblant.", "Extraer un CD necesita la sesión del disco y el codificador que viven en el reproductor en modo completo. El motor de reproducción integrado no expone una interfaz de extracción, así que esta versión le pasa la tarea a Windows Media Player Legacy en vez de fingir que la hace.", "L'estrazione richiede la sessione del disco e il codificatore del lettore in modalità completa. Il motore di riproduzione integrato non espone un'interfaccia di estrazione, quindi questa versione affida il compito a Windows Media Player Legacy invece di fingere di farlo.", "Extrair um CD precisa da sessão do disco e do codificador que ficam no player em modo completo. O motor de reprodução integrado não expõe uma interface de extração, então esta versão entrega a tarefa ao Windows Media Player Legacy em vez de fingir que a faz." },
            { "Burn a disc", "Disc brennen", "Graver un disque", "Grabar un disco", "Masterizza un disco", "Gravar um disco" },
            { "Burning is a full-mode operation in the WMP engine. This build lists the optical drives it can see and hands the burn to Windows Media Player Legacy.", "Brennen ist im WMP-Engine eine Operation des Vollmodus. Diese Version listet die sichtbaren optischen Laufwerke und übergibt das Brennen an Windows Media Player Legacy.", "La gravure est une opération du mode complet dans le moteur WMP. Cette version liste les lecteurs optiques qu'elle voit et confie la gravure à Windows Media Player Legacy.", "Grabar es una operación del modo completo en el motor de WMP. Esta versión lista las unidades ópticas que ve y le pasa la grabación a Windows Media Player Legacy.", "La masterizzazione è un'operazione della modalità completa nel motore WMP. Questa versione elenca le unità ottiche che vede e affida la masterizzazione a Windows Media Player Legacy.", "Gravar é uma operação do modo completo no motor do WMP. Esta versão lista as unidades ópticas que vê e entrega a gravação ao Windows Media Player Legacy." },
            { "Sync to a device", "Auf ein Gerät synchronisieren", "Synchroniser vers un appareil", "Sincronizar con un dispositivo", "Sincronizza con un dispositivo", "Sincronizar com um dispositivo" },
            { "Device sync uses the WMP portable-device stack, which is only available in full mode. Removable drives visible to this app are listed below.", "Die Gerätesynchronisierung nutzt den Portable-Device-Stack von WMP, der nur im Vollmodus verfügbar ist. Die für diese App sichtbaren Wechseldatenträger stehen unten.", "La synchronisation utilise la pile de périphériques portables de WMP, disponible uniquement en mode complet. Les lecteurs amovibles visibles par cette application sont listés ci-dessous.", "La sincronización usa la pila de dispositivos portátiles de WMP, que solo existe en modo completo. Abajo se listan las unidades extraíbles que ve esta aplicación.", "La sincronizzazione usa lo stack dei dispositivi portatili di WMP, disponibile solo in modalità completa. Qui sotto sono elencate le unità rimovibili visibili a questa app.", "A sincronização usa a pilha de dispositivos portáteis do WMP, disponível apenas no modo completo. As unidades removíveis visíveis para este app estão listadas abaixo." },
            { "No optical drive detected on this machine.", "Auf diesem Rechner wurde kein optisches Laufwerk gefunden.", "Aucun lecteur optique détecté sur cet ordinateur.", "No se detectó ninguna unidad óptica en este equipo.", "Nessuna unità ottica rilevata su questo computer.", "Nenhuma unidade óptica detectada neste computador." },
            { "No removable drives detected on this machine.", "Auf diesem Rechner wurden keine Wechseldatenträger gefunden.", "Aucun lecteur amovible détecté sur cet ordinateur.", "No se detectó ninguna unidad extraíble en este equipo.", "Nessuna unità rimovibile rilevata su questo computer.", "Nenhuma unidade removível detectada neste computador." },
            { "Removable", "Wechseldatenträger", "Amovible", "Extraíble", "Rimovibile", "Removível" },
            { "ready", "bereit", "prêt", "lista", "pronta", "pronta" },
            { "no media", "kein Datenträger", "aucun support", "sin disco", "nessun supporto", "sem mídia" },

            // ---- window captions, file dialogs and message boxes built in code ----
            { "Media Player", "Medienwiedergabe", "Lecteur multimédia", "Reproductor multimedia", "Lettore multimediale", "Reprodutor de mídia" },
            { "Media Player - Dark", "Medienwiedergabe - Dark", "Lecteur multimédia - Dark", "Reproductor multimedia - Dark", "Lettore multimediale - Dark", "Reprodutor de mídia - Dark" },
            { "Tools - Media Player Dark", "Werkzeuge - Medienwiedergabe Dark", "Outils - Lecteur multimédia Dark", "Herramientas - Reproductor multimedia Dark", "Strumenti - Lettore multimediale Dark", "Ferramentas - Reprodutor de mídia Dark" },
            { "Vocal remover (AI)", "Gesangsentferner (KI)", "Suppression des voix (IA)", "Separador de voces (IA)", "Rimozione voce (IA)", "Removedor de vocais (IA)" },
            { "Library folders", "Bibliotheksordner", "Dossiers de la bibliothèque", "Carpetas de la biblioteca", "Cartelle della libreria", "Pastas da biblioteca" },
            { "Open media", "Medien öffnen", "Ouvrir un média", "Abrir medios", "Apri contenuti multimediali", "Abrir mídia" },
            { "Choose a media file", "Mediendatei wählen", "Choisir un fichier multimédia", "Elegir un archivo multimedia", "Scegli un file multimediale", "Escolher um arquivo de mídia" },
            { "Save playlist", "Wiedergabeliste speichern", "Enregistrer la liste de lecture", "Guardar lista de reproducción", "Salva playlist", "Salvar lista de reprodução" },
            { "Load playlist", "Wiedergabeliste laden", "Charger une liste de lecture", "Cargar lista de reproducción", "Carica playlist", "Carregar lista de reprodução" },
            { "Export library as CSV", "Bibliothek als CSV exportieren", "Exporter la bibliothèque en CSV", "Exportar biblioteca como CSV", "Esporta libreria come CSV", "Exportar biblioteca como CSV" },
            { "Export library as HTML", "Bibliothek als HTML exportieren", "Exporter la bibliothèque en HTML", "Exportar biblioteca como HTML", "Esporta libreria come HTML", "Exportar biblioteca como HTML" },
            { "Save the reel", "Reel speichern", "Enregistrer le reel", "Guardar el reel", "Salva il reel", "Salvar o reel" },
            { "Add a folder to the library", "Ordner zur Bibliothek hinzufügen", "Ajouter un dossier à la bibliothèque", "Añadir una carpeta a la biblioteca", "Aggiungi una cartella alla libreria", "Adicionar uma pasta à biblioteca" },
            { "Add every supported media file in a folder", "Alle unterstützten Mediendateien eines Ordners hinzufügen", "Ajouter tous les fichiers multimédias pris en charge d'un dossier", "Añadir todos los archivos multimedia compatibles de una carpeta", "Aggiungi tutti i file multimediali supportati di una cartella", "Adicionar todos os arquivos de mídia compatíveis de uma pasta" },
            { "Where organized files should go", "Wohin organisierte Dateien kommen sollen", "Où placer les fichiers organisés", "Adónde deben ir los archivos organizados", "Dove devono andare i file organizzati", "Para onde devem ir os arquivos organizados" },
            { "Choose the folder that now holds the missing files", "Ordner wählen, der die fehlenden Dateien jetzt enthält", "Choisissez le dossier qui contient maintenant les fichiers manquants", "Elige la carpeta que ahora contiene los archivos faltantes", "Scegli la cartella che ora contiene i file mancanti", "Escolha a pasta que agora contém os arquivos ausentes" },
            { "Apply tag proposals", "Tag-Vorschläge anwenden", "Appliquer les propositions de balises", "Aplicar propuestas de etiquetas", "Applica le proposte di tag", "Aplicar propostas de tags" },
            { "Apply album details", "Albumdetails anwenden", "Appliquer les détails de l'album", "Aplicar los datos del álbum", "Applica i dettagli dell'album", "Aplicar os dados do álbum" },
            { "Auto-tag", "Automatisch taggen", "Étiquetage automatique", "Etiquetado automático", "Tag automatici", "Tags automáticas" },
            { "Remove duplicates", "Duplikate entfernen", "Supprimer les doublons", "Quitar duplicados", "Rimuovi duplicati", "Remover duplicatas" },
            { "freedb metadata", "freedb-Metadaten", "Métadonnées freedb", "Metadatos de freedb", "Metadati freedb", "Metadados do freedb" },
            { "(unchanged)", "(unverändert)", "(inchangé)", "(sin cambios)", "(invariato)", "(inalterado)" },
            { "WmpDark hit an error but kept running.\n\n{0}\n\nDetails were written to {1}", "WmpDark ist auf einen Fehler gestoßen, läuft aber weiter.\n\n{0}\n\nDetails wurden nach {1} geschrieben", "WmpDark a rencontré une erreur mais continue de fonctionner.\n\n{0}\n\nLes détails ont été écrits dans {1}", "WmpDark encontró un error pero siguió funcionando.\n\n{0}\n\nLos detalles se escribieron en {1}", "WmpDark ha incontrato un errore ma continua a funzionare.\n\n{0}\n\nI dettagli sono stati scritti in {1}", "O WmpDark encontrou um erro, mas continua funcionando.\n\n{0}\n\nOs detalhes foram gravados em {1}" },
            { "Write tags to {0} file(s)?\n\nOnly the fields each ticked row names are written; audio is never re-encoded and no cover file is created.", "Tags in {0} Datei(en) schreiben?\n\nEs werden nur die Felder geschrieben, die jede angekreuzte Zeile nennt; Audio wird nie neu kodiert und es wird keine Cover-Datei erstellt.", "Écrire les balises dans {0} fichier(s) ?\n\nSeuls les champs indiqués par chaque ligne cochée sont écrits ; l'audio n'est jamais réencodé et aucun fichier de pochette n'est créé.", "¿Escribir las etiquetas en {0} archivo(s)?\n\nSolo se escriben los campos que indica cada fila marcada; el audio nunca se recodifica y no se crea ningún archivo de carátula.", "Scrivere i tag in {0} file?\n\nVengono scritti solo i campi indicati da ogni riga selezionata; l'audio non viene mai ricodificato e non viene creato alcun file di copertina.", "Gravar as tags em {0} arquivo(s)?\n\nSó os campos indicados por cada linha marcada são gravados; o áudio nunca é recodificado e nenhum arquivo de capa é criado." },
            { "Write the album details to {0} file(s)?\n\nAlbum: {1}\nAlbum artist: {2}\nYear: {3}\n\nSource: {4}\nOnly these album fields are written; track titles and artists stay as they are.", "Albumdetails in {0} Datei(en) schreiben?\n\nAlbum: {1}\nAlbum-Interpret: {2}\nJahr: {3}\n\nQuelle: {4}\nNur diese Albumfelder werden geschrieben; Titelnamen und Interpreten bleiben unverändert.", "Écrire les détails de l'album dans {0} fichier(s) ?\n\nAlbum : {1}\nArtiste de l'album : {2}\nAnnée : {3}\n\nSource : {4}\nSeuls ces champs de l'album sont écrits ; les titres et les artistes des pistes restent tels quels.", "¿Escribir los datos del álbum en {0} archivo(s)?\n\nÁlbum: {1}\nArtista del álbum: {2}\nAño: {3}\n\nFuente: {4}\nSolo se escriben estos campos del álbum; los títulos y artistas de las pistas se quedan como están.", "Scrivere i dettagli dell'album in {0} file?\n\nAlbum: {1}\nArtista dell'album: {2}\nAnno: {3}\n\nFonte: {4}\nVengono scritti solo questi campi dell'album; i titoli e gli artisti dei brani restano come sono.", "Gravar os dados do álbum em {0} arquivo(s)?\n\nÁlbum: {1}\nArtista do álbum: {2}\nAno: {3}\n\nFonte: {4}\nSó esses campos do álbum são gravados; os títulos e artistas das faixas ficam como estão." },
            { "Auto-tag {0} track(s)?\n\nEach track is matched against MusicBrainz and iTunes, and the best match above 65% is written. Existing values are replaced.", "{0} Titel automatisch taggen?\n\nJeder Titel wird mit MusicBrainz und iTunes abgeglichen, und die beste Übereinstimmung über 65 % wird geschrieben. Vorhandene Werte werden ersetzt.", "Étiqueter automatiquement {0} titre(s) ?\n\nChaque titre est comparé à MusicBrainz et iTunes, et la meilleure correspondance au-dessus de 65 % est écrite. Les valeurs existantes sont remplacées.", "¿Etiquetar automáticamente {0} pista(s)?\n\nCada pista se compara con MusicBrainz e iTunes, y se escribe la mejor coincidencia por encima del 65 %. Los valores existentes se reemplazan.", "Applicare i tag automatici a {0} brano/i?\n\nOgni brano viene confrontato con MusicBrainz e iTunes e viene scritta la migliore corrispondenza sopra il 65%. I valori esistenti vengono sostituiti.", "Aplicar tags automáticas em {0} faixa(s)?\n\nCada faixa é comparada com MusicBrainz e iTunes, e a melhor correspondência acima de 65% é gravada. Os valores existentes são substituídos." },
            { "Copy {0} file(s) now?\n\nTargets are renamed and folders are created as needed.", "{0} Datei(en) jetzt kopieren?\n\nZiele werden umbenannt und Ordner bei Bedarf erstellt.", "Copier {0} fichier(s) maintenant ?\n\nLes cibles sont renommées et les dossiers créés au besoin.", "¿Copiar {0} archivo(s) ahora?\n\nLos destinos se renombran y las carpetas se crean según haga falta.", "Copiare {0} file adesso?\n\nLe destinazioni vengono rinominate e le cartelle create se necessario.", "Copiar {0} arquivo(s) agora?\n\nOs destinos são renomeados e as pastas são criadas conforme necessário." },
            { "Move {0} file(s) now?\n\nTargets are renamed and folders are created as needed.", "{0} Datei(en) jetzt verschieben?\n\nZiele werden umbenannt und Ordner bei Bedarf erstellt.", "Déplacer {0} fichier(s) maintenant ?\n\nLes cibles sont renommées et les dossiers créés au besoin.", "¿Mover {0} archivo(s) ahora?\n\nLos destinos se renombran y las carpetas se crean según haga falta.", "Spostare {0} file adesso?\n\nLe destinazioni vengono rinominate e le cartelle create se necessario.", "Mover {0} arquivo(s) agora?\n\nOs destinos são renomeados e as pastas são criadas conforme necessário." },
            { "Move {0} file(s) to the Recycle Bin?", "{0} Datei(en) in den Papierkorb verschieben?", "Déplacer {0} fichier(s) vers la Corbeille ?", "¿Mover {0} archivo(s) a la Papelera de reciclaje?", "Spostare {0} file nel Cestino?", "Mover {0} arquivo(s) para a Lixeira?" },
            { "Write the disc's artist, album and track titles to the {0} playlist file(s)?", "Interpret, Album und Titelnamen der Disc in die {0} Wiedergabeliste(n) schreiben?", "Écrire l'artiste, l'album et les titres du disque dans les {0} fichier(s) de liste de lecture ?", "¿Escribir el artista, el álbum y los títulos de las pistas del disco en {0} archivo(s) de lista de reproducción?", "Scrivere artista, album e titoli dei brani del disco nei {0} file di playlist?", "Gravar o artista, o álbum e os títulos das faixas do disco nos {0} arquivo(s) de lista de reprodução?" },
            { "Turn off Controlled folder access for this PC?\n\nIt is the Windows protection that stops unknown programs from writing in Music, Documents, Pictures and Videos. With it off, this player (and any other program) can write there without being allowed first. You can turn it back on here or in Windows Security.", "Überwachten Ordnerzugriff für diesen PC ausschalten?\n\nEr ist der Windows-Schutz, der unbekannte Programme am Schreiben in Musik, Dokumente, Bilder und Videos hindert. Ausgeschaltet können dieser Player (und jedes andere Programm) dort schreiben, ohne vorher erlaubt worden zu sein. Du kannst ihn hier oder in der Windows-Sicherheit wieder einschalten.", "Désactiver l'Accès contrôlé aux dossiers pour ce PC ?\n\nC'est la protection Windows qui empêche les programmes inconnus d'écrire dans Musique, Documents, Images et Vidéos. Une fois désactivée, ce lecteur (et tout autre programme) peut y écrire sans autorisation préalable. Vous pouvez la réactiver ici ou dans Sécurité Windows.", "¿Desactivar el Acceso controlado a carpetas para este equipo?\n\nEs la protección de Windows que impide que programas desconocidos escriban en Música, Documentos, Imágenes y Vídeos. Con ella desactivada, este reproductor (y cualquier otro programa) puede escribir ahí sin que se le permita antes. Puedes volver a activarla aquí o en Seguridad de Windows.", "Disattivare l'Accesso controllato alle cartelle per questo PC?\n\nÈ la protezione di Windows che impedisce ai programmi sconosciuti di scrivere in Musica, Documenti, Immagini e Video. Se è disattivata, questo lettore (e qualsiasi altro programma) può scrivere lì senza essere autorizzato prima. Puoi riattivarla qui o in Sicurezza di Windows.", "Desativar o Acesso controlado a pastas para este PC?\n\nÉ a proteção do Windows que impede programas desconhecidos de gravar em Música, Documentos, Imagens e Vídeos. Com ela desativada, este reprodutor (e qualquer outro programa) pode gravar ali sem ser permitido antes. Você pode reativá-la aqui ou na Segurança do Windows." },
            // ---- missing disc review window ----
            { "Missing disc…", "Fehlende CD…", "Disque manquant…", "Disco faltante…", "Disco mancante…", "Disco ausente…" },
            { "Missing disc - WmpDark", "Fehlende CD - WmpDark", "Disque manquant - WmpDark", "Disco faltante - WmpDark", "Disco mancante - WmpDark", "Disco ausente - WmpDark" },
            { "MISSING DISC  ·  METADATA REVIEW", "FEHLENDE CD  ·  METADATEN-PRÜFUNG", "DISQUE MANQUANT  ·  RÉVISION DES MÉTADONNÉES", "DISCO FALTANTE  ·  REVISIÓN DE METADATOS", "DISCO MANCANTE  ·  REVISIONE METADATI", "DISCO AUSENTE  ·  REVISÃO DE METADADOS" },
            { "Disc that is not in the library", "CD, die nicht in der Bibliothek ist", "Disque absent de la bibliothèque", "Disco que no está en la biblioteca", "Disco non presente nella libreria", "Disco que não está na biblioteca" },
            { "Ask MusicBrainz, Discogs, iTunes and Deezer by album, by track and by free text. Each candidate carries its source, label and facet; confirm before tagging.", "MusicBrainz, Discogs, iTunes und Deezer nach Album, Titel und freiem Text fragen. Jeder Kandidat nennt Quelle, Label und Facette; vor dem Taggen bestätigen.", "Interroger MusicBrainz, Discogs, iTunes et Deezer par album, par piste et en texte libre. Chaque candidat indique sa source, son label et sa facette ; confirmez avant d'étiqueter.", "Consulta MusicBrainz, Discogs, iTunes y Deezer por álbum, por pista y por texto libre. Cada candidato indica su fuente, sello y faceta; confirma antes de etiquetar.", "Interroga MusicBrainz, Discogs, iTunes e Deezer per album, per brano e a testo libero. Ogni candidato riporta fonte, etichetta e sfaccettatura; conferma prima di taggare.", "Consulte MusicBrainz, Discogs, iTunes e Deezer por álbum, por faixa e por texto livre. Cada candidato traz fonte, selo e faceta; confirme antes de etiquetar." },
            { "Search online", "Online suchen", "Rechercher en ligne", "Buscar en línea", "Cerca online", "Pesquisar on-line" },
            { "Bar code or disc text", "Barcode oder Disc-Text", "Code-barres ou texte du disque", "Código de barras o texto del disco", "Codice a barre o testo del disco", "Código de barras ou texto do disco" },
            { "Look up bar code", "Barcode suchen", "Chercher par code-barres", "Buscar por código de barras", "Cerca per codice a barre", "Pesquisar por código de barras" },
            { "No cover", "Kein Cover", "Pas de pochette", "Sin carátula", "Nessuna copertina", "Sem capa" },
            { "Searching by bar code {0}…", "Suche nach Barcode {0}…", "Recherche par code-barres {0}…", "Buscando por código de barras {0}…", "Ricerca per codice a barre {0}…", "Pesquisando por código de barras {0}…" },
            { "{0} release(s) for {1}", "{0} Veröffentlichung(en) für {1}", "{0} édition(s) pour {1}", "{0} edición(es) para {1}", "{0} edizione/i per {1}", "{0} lançamento(s) para {1}" },
            { "No release found for bar code {0}.", "Keine Veröffentlichung für Barcode {0} gefunden.", "Aucune édition trouvée pour le code-barres {0}.", "No se encontró ninguna edición con el código de barras {0}.", "Nessuna edizione trovata per il codice a barre {0}.", "Nenhum lançamento encontrado para o código de barras {0}." },
            { "A bar code has 8 to 14 digits. Scan it again or type the digits only.", "Ein Barcode hat 8 bis 14 Ziffern. Scanne ihn erneut oder tippe nur die Ziffern ein.", "Un code-barres a 8 à 14 chiffres. Scannez-le à nouveau ou tapez seulement les chiffres.", "Un código de barras tiene de 8 a 14 dígitos. Escanéalo otra vez o escribe solo los dígitos.", "Un codice a barre ha da 8 a 14 cifre. Scansionalo di nuovo o digita solo le cifre.", "Um código de barras tem de 8 a 14 dígitos. Escaneie de novo ou digite só os dígitos." },
            { "Type a bar code or the text printed on the disc.", "Gib einen Barcode oder den auf der CD gedruckten Text ein.", "Saisissez un code-barres ou le texte imprimé sur le disque.", "Escribe un código de barras o el texto impreso en el disco.", "Digita un codice a barre o il testo stampato sul disco.", "Digite um código de barras ou o texto impresso no disco." },
            { "Metadata mode is off: the bar code lookup was not sent.", "Der Metadaten-Modus ist aus: Die Barcode-Suche wurde nicht gesendet.", "Le mode métadonnées est désactivé : la recherche par code-barres n'a pas été envoyée.", "El modo de metadatos está apagado: la búsqueda por código de barras no se envió.", "La modalità metadati è spenta: la ricerca per codice a barre non è stata inviata.", "O modo de metadados está desligado: a pesquisa por código de barras não foi enviada." },
            { "Open source page", "Quellseite öffnen", "Ouvrir la page source", "Abrir página de origen", "Apri pagina di origine", "Abrir página de origem" },
            { "Verify on YouTube", "Auf YouTube prüfen", "Vérifier sur YouTube", "Verificar en YouTube", "Verifica su YouTube", "Verificar no YouTube" },
            { "Nothing is written to the library. The resolver returns evidence, never a verdict; a disc with only a recording match is marked as such and sent to human review.", "Nichts wird in die Bibliothek geschrieben. Der Resolver liefert Belege, kein Urteil; eine CD, bei der nur die Aufnahme übereinstimmt, wird so gekennzeichnet und zur menschlichen Prüfung gegeben.", "Rien n'est écrit dans la bibliothèque. Le résolveur fournit des preuves, jamais un verdict ; un disque dont seule la prise est confirmée est signalé comme tel et renvoyé à une vérification humaine.", "No se escribe nada en la biblioteca. El resolvedor entrega evidencia, nunca un veredicto; un disco con solo coincidencia de grabación se marca así y pasa a revisión humana.", "Niente viene scritto nella libreria. Il resolver fornisce prove, mai un verdetto; un disco con la sola corrispondenza della registrazione viene contrassegnato e inviato alla verifica umana.", "Nada é gravado na biblioteca. O resolvedor entrega evidências, nunca um veredicto; um disco com apenas correspondência de gravação é marcado assim e vai para revisão humana." },
            { "Searching MusicBrainz, Discogs, iTunes and Deezer…", "MusicBrainz, Discogs, iTunes und Deezer werden durchsucht…", "Recherche dans MusicBrainz, Discogs, iTunes et Deezer…", "Buscando en MusicBrainz, Discogs, iTunes y Deezer…", "Ricerca in MusicBrainz, Discogs, iTunes e Deezer…", "Pesquisando em MusicBrainz, Discogs, iTunes e Deezer…" },
            { "No candidate.", "Kein Kandidat.", "Aucun candidat.", "Ningún candidato.", "Nessun candidato.", "Nenhum candidato." },
            { "{0} candidates  ·  {1} with a matching album  ·  {2} recording-only", "{0} Kandidaten  ·  {1} mit passendem Album  ·  {2} nur Aufnahme", "{0} candidats  ·  {1} avec un album correspondant  ·  {2} prise seule", "{0} candidatos  ·  {1} con álbum coincidente  ·  {2} solo grabación", "{0} candidati  ·  {1} con album corrispondente  ·  {2} solo registrazione", "{0} candidatos  ·  {1} com álbum correspondente  ·  {2} só gravação" },
            { "Nothing to confirm. Check the artist, album and track spelling.", "Nichts zu bestätigen. Prüfe die Schreibweise von Interpret, Album und Titel.", "Rien à confirmer. Vérifiez l'orthographe de l'artiste, de l'album et du titre.", "Nada que confirmar. Revisa la ortografía del artista, el álbum y la pista.", "Niente da confermare. Controlla l'ortografia di artista, album e brano.", "Nada a confirmar. Verifique a grafia de artista, álbum e faixa." },
            { "Search failed: {0}", "Suche fehlgeschlagen: {0}", "Échec de la recherche : {0}", "Falló la búsqueda: {0}", "Ricerca non riuscita: {0}", "Falha na pesquisa: {0}" },
            { "matches your proposal (album {0})", "passt zu deinem Vorschlag (Album {0})", "correspond à votre proposition (album {0})", "coincide con tu propuesta (álbum {0})", "corrisponde alla tua proposta (album {0})", "coincide com a sua proposta (álbum {0})" },
            { "does not match your proposal (album {0})", "passt nicht zu deinem Vorschlag (Album {0})", "ne correspond pas à votre proposition (album {0})", "no coincide con tu propuesta (álbum {0})", "non corrisponde alla tua proposta (album {0})", "não coincide com a sua proposta (álbum {0})" },
            { "track in tracklist", "Titel in der Titelliste", "piste dans la liste", "pista en la lista", "brano nella tracklist", "faixa na lista" },
            { "track not in tracklist", "Titel nicht in der Titelliste", "piste absente de la liste", "pista fuera de la lista", "brano non nella tracklist", "faixa fora da lista" },
            { "Label: {0}", "Label: {0}", "Label : {0}", "Sello: {0}", "Etichetta: {0}", "Selo: {0}" },
            { "Facet: {0}", "Facette: {0}", "Facette : {0}", "Faceta: {0}", "Sfaccettatura: {0}", "Faceta: {0}" },
            { "Source: {0}", "Quelle: {0}", "Source : {0}", "Fuente: {0}", "Fonte: {0}", "Fonte: {0}" },
            { "(none)", "(keine)", "(aucun)", "(ninguno)", "(nessuno)", "(nenhum)" },
            { "Compare two local files", "Zwei lokale Dateien vergleichen", "Comparer deux fichiers locaux", "Comparar dos archivos locales", "Confronta due file locali", "Comparar dois arquivos locais" },
            { "Chromaprint fingerprint of the first 120 seconds, best alignment inside ±90 s. Threshold 0.35. No network, no AcoustID key.", "Chromaprint-Fingerabdruck der ersten 120 Sekunden, beste Ausrichtung innerhalb von ±90 s. Schwelle 0,35. Kein Netzwerk, kein AcoustID-Schlüssel.", "Empreinte Chromaprint des 120 premières secondes, meilleur alignement dans ±90 s. Seuil 0,35. Sans réseau, sans clé AcoustID.", "Huella Chromaprint de los primeros 120 segundos, mejor alineación dentro de ±90 s. Umbral 0,35. Sin red y sin clave de AcoustID.", "Impronta Chromaprint dei primi 120 secondi, migliore allineamento entro ±90 s. Soglia 0,35. Nessuna rete, nessuna chiave AcoustID.", "Impressão Chromaprint dos primeiros 120 segundos, melhor alinhamento dentro de ±90 s. Limiar 0,35. Sem rede e sem chave AcoustID." },
            { "File A", "Datei A", "Fichier A", "Archivo A", "File A", "Arquivo A" },
            { "File B", "Datei B", "Fichier B", "Archivo B", "File B", "Arquivo B" },
            { "Browse…", "Durchsuchen…", "Parcourir…", "Examinar…", "Sfoglia…", "Procurar…" },
            { "Compare", "Vergleichen", "Comparer", "Comparar", "Confronta", "Comparar" },
            { "fpcalc: NOT FOUND", "fpcalc: NICHT GEFUNDEN", "fpcalc : INTROUVABLE", "fpcalc: NO ENCONTRADO", "fpcalc: NON TROVATO", "fpcalc: NÃO ENCONTRADO" },
            { "Fingerprinting both files…", "Beide Dateien werden berechnet…", "Empreinte des deux fichiers…", "Calculando la huella de ambos archivos…", "Calcolo dell'impronta dei due file…", "Calculando a impressão dos dois arquivos…" },
            { "No comparison: {0}", "Kein Vergleich: {0}", "Aucune comparaison : {0}", "Sin comparación: {0}", "Nessun confronto: {0}", "Sem comparação: {0}" },
            { "Similarity {0}  ·  {1}  ·  offset {2} s  ·  {3} / {4} frames  ·  threshold 0.35", "Ähnlichkeit {0}  ·  {1}  ·  Versatz {2} s  ·  {3} / {4} Frames  ·  Schwelle 0,35", "Similarité {0}  ·  {1}  ·  décalage {2} s  ·  {3} / {4} trames  ·  seuil 0,35", "Similitud {0}  ·  {1}  ·  desfase {2} s  ·  {3} / {4} tramas  ·  umbral 0,35", "Somiglianza {0}  ·  {1}  ·  scarto {2} s  ·  {3} / {4} frame  ·  soglia 0,35", "Similaridade {0}  ·  {1}  ·  deslocamento {2} s  ·  {3} / {4} quadros  ·  limiar 0,35" },
            { "same recording (probable)", "gleiche Aufnahme (wahrscheinlich)", "même enregistrement (probable)", "misma grabación (probable)", "stessa registrazione (probabile)", "mesma gravação (provável)" },
            { "different", "unterschiedlich", "différent", "diferente", "diverso", "diferente" },
            { "Comparison failed: {0}", "Vergleich fehlgeschlagen: {0}", "Échec de la comparaison : {0}", "Falló la comparación: {0}", "Confronto non riuscito: {0}", "Falha na comparação: {0}" },

            // ---- missing disc review window: candidate line ----
            { "no label", "kein Label", "sans label", "sin sello", "nessuna etichetta", "sem selo" },
            { "tracklist match", "Treffer in der Titelliste", "présent dans la liste", "coincide en la lista", "presente nella tracklist", "na lista de faixas" },
            { "album only", "nur Album", "album seulement", "solo álbum", "solo album", "só álbum" },

            // ---- metadata mode selector ----
            { "Metadata mode", "Metadaten-Modus", "Mode métadonnées", "Modo de metadatos", "Modalità metadati", "Modo de metadados" },
            { "Off — no network", "Aus — kein Netzwerk", "Désactivé — aucun réseau", "Apagado — sin red", "Spento — nessuna rete", "Desligado — sem rede" },
            { "Search metadata", "Metadaten suchen", "Rechercher les métadonnées", "Buscar metadatos", "Cerca metadati", "Pesquisar metadados" },
            { "Search + verify on YouTube", "Suchen + auf YouTube prüfen", "Rechercher + vérifier sur YouTube", "Buscar + verificar en YouTube", "Cerca + verifica su YouTube", "Pesquisar + verificar no YouTube" },
            { "Audio fingerprint", "Audio-Fingerabdruck", "Empreinte audio", "Huella de audio", "Impronta audio", "Impressão de áudio" },
            { "Off: nothing leaves this computer. Search: Discogs, MusicBrainz, iTunes, Deezer and the local catalogue. Verify: adds a YouTube search link to check by ear. Audio: fingerprints with the bundled fpcalc; AcoustID needs a key, otherwise compare two local files A-B.", "Aus: Es verlässt nichts diesen Computer. Suchen: Discogs, MusicBrainz, iTunes, Deezer und der lokale Katalog. Prüfen: ergänzt einen YouTube-Suchlink zum Nachhören. Audio: erstellt einen Fingerabdruck mit dem mitgelieferten fpcalc; AcoustID braucht einen Schlüssel, sonst zwei lokale Dateien im A-B-Vergleich prüfen.", "Désactivé : rien ne quitte cet ordinateur. Recherche : Discogs, MusicBrainz, iTunes, Deezer et le catalogue local. Vérifier : ajoute un lien de recherche YouTube pour écouter. Audio : empreinte avec le fpcalc fourni ; AcoustID nécessite une clé, sinon comparez deux fichiers locaux en A-B.", "Apagado: nada sale de este equipo. Buscar: Discogs, MusicBrainz, iTunes, Deezer y el catálogo local. Verificar: añade un enlace de búsqueda en YouTube para confirmar de oído. Audio: genera la huella con el fpcalc incluido; AcoustID necesita una clave, si no, compara dos archivos locales en A-B.", "Spento: nulla esce da questo computer. Cerca: Discogs, MusicBrainz, iTunes, Deezer e il catalogo locale. Verifica: aggiunge un link di ricerca YouTube per controllare a orecchio. Audio: impronta con il fpcalc incluso; AcoustID richiede una chiave, altrimenti confronta due file locali in A-B.", "Desligado: nada sai deste computador. Pesquisar: Discogs, MusicBrainz, iTunes, Deezer e o catálogo local. Verificar: adiciona um link de pesquisa no YouTube para conferir de ouvido. Áudio: gera a impressão com o fpcalc incluído; o AcoustID precisa de uma chave, senão compare dois arquivos locais em A-B." },
            { "Metadata mode is off: no request was sent.", "Der Metadaten-Modus ist aus: Es wurde keine Anfrage gesendet.", "Le mode métadonnées est désactivé : aucune requête n'a été envoyée.", "El modo de metadatos está apagado: no se envió ninguna petición.", "La modalità metadati è spenta: nessuna richiesta è stata inviata.", "O modo de metadados está desligado: nenhuma requisição foi enviada." },
            { "Same recording (probable): {0}", "Gleiche Aufnahme (wahrscheinlich): {0}", "Même enregistrement (probable) : {0}", "Misma grabación (probable): {0}", "Stessa registrazione (probabile): {0}", "Mesma gravação (provável): {0}" },
            { "Yes", "Ja", "Oui", "Sí", "Sì", "Sim" },
            { "No", "Nein", "Non", "No", "No", "Não" },
            { "Audio mode: only the fingerprint runs; AcoustID needs a key, otherwise compare two local files A-B.", "Audio-Modus: Nur der Fingerabdruck läuft; AcoustID braucht einen Schlüssel, sonst zwei lokale Dateien im A-B-Vergleich prüfen.", "Mode audio : seule l'empreinte s'exécute ; AcoustID nécessite une clé, sinon comparez deux fichiers locaux en A-B.", "Modo de audio: solo se ejecuta la huella; AcoustID necesita una clave, si no, compara dos archivos locales en A-B.", "Modalità audio: gira solo l'impronta; AcoustID richiede una chiave, altrimenti confronta due file locali in A-B.", "Modo de áudio: só a impressão roda; o AcoustID precisa de uma chave, senão compare dois arquivos locais em A-B." },

        };
    }
}

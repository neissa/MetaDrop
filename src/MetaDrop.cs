// MetaDrop : fenêtre glisser-déposer qui affiche les métadonnées d'un fichier (via ExifTool embarqué)
// et exporte le rapport en PDF (via Edge headless). Compilé avec le csc.exe de Windows, voir build.cmd.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;

class Entry { public string Group, Tag, Value; }

static class Program
{
    [STAThread]
    static void Main(string[] args)
    {
        // Mode test sans fenêtre : MetaDrop.exe --report sortie.html fichier1 [fichier2...]
        if (args.Length > 2 && args[0] == "--report")
        {
            var f = new MainForm(new string[0]);
            File.WriteAllText(args[1], f.BuildReport(args.Length > 2 ? new List<string>(args).GetRange(2, args.Length - 2).ToArray() : new string[0]), new UTF8Encoding(true));
            return;
        }
        Application.EnableVisualStyles();
        Application.Run(new MainForm(args));
    }
}

class MainForm : Form
{
    Label drop;
    Button btnBrowse, btnPdf;
    WebBrowser wb;
    string html = "";
    string firstFile = "";
    string exifExe;
    readonly object gate = new object();
    bool busy;

    public MainForm(string[] args)
    {
        Text = "MetaDrop - analyse de métadonnées";
        Width = 1000; Height = 760;
        StartPosition = FormStartPosition.CenterScreen;
        AllowDrop = true;

        wb = new WebBrowser { Dock = DockStyle.Fill, ScriptErrorsSuppressed = true, AllowWebBrowserDrop = false };
        wb.Navigating += OnNavigating;
        Controls.Add(wb); // Fill ajouté en premier : il prend l'espace restant

        var top = new Panel { Dock = DockStyle.Top, Height = 100, Padding = new Padding(10) };
        var right = new Panel { Dock = DockStyle.Right, Width = 190, Padding = new Padding(10, 0, 0, 0) };
        btnBrowse = new Button { Text = "Parcourir...", Dock = DockStyle.Top, Height = 42 };
        btnPdf = new Button { Text = "Exporter en PDF", Dock = DockStyle.Bottom, Height = 42, Enabled = false };
        btnBrowse.Click += delegate { Browse(); };
        btnPdf.Click += delegate { ExportPdf(); };
        right.Controls.Add(btnBrowse);
        right.Controls.Add(btnPdf);
        drop = new Label
        {
            Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter, BorderStyle = BorderStyle.FixedSingle,
            BackColor = Color.FromArgb(235, 244, 255), Font = new Font("Segoe UI", 13f),
            Text = "Déposez un ou plusieurs fichiers ici", AllowDrop = true
        };
        top.Controls.Add(drop);
        top.Controls.Add(right);
        Controls.Add(top);

        // WebBrowser ne supporte pas AllowDrop (NotSupportedException) : seuls ces contrôles reçoivent les dépôts.
        foreach (Control c in new Control[] { this, top, drop })
        {
            c.AllowDrop = true;
            c.DragEnter += OnDragEnter;
            c.DragDrop += OnDragDrop;
        }

        wb.DocumentText = Page("<p style='margin:40px;color:#555;font-size:15px'>Aucun fichier analysé pour l'instant.<br/>Glissez-déposez un fichier (photo, vidéo, Word, Excel, PDF...) dans la zone ci-dessus.</p>");

        // Prépare ExifTool en tâche de fond dès l'ouverture (extraction unique au premier lancement).
        ThreadPool.QueueUserWorkItem(delegate { try { EnsureExif(); } catch { } });

        if (args.Length > 0)
        {
            Shown += delegate { Analyze(args); };
        }
    }

    void OnDragEnter(object s, DragEventArgs e)
    {
        e.Effect = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
    }

    void OnDragDrop(object s, DragEventArgs e)
    {
        var files = e.Data.GetData(DataFormats.FileDrop) as string[];
        if (files != null && files.Length > 0) Analyze(files);
    }

    void OnNavigating(object s, WebBrowserNavigatingEventArgs e)
    {
        string u = e.Url.ToString();
        if (u.StartsWith("http", StringComparison.OrdinalIgnoreCase))
        {
            e.Cancel = true;
            try { Process.Start(u); } catch { }
        }
    }

    void Browse()
    {
        using (var d = new OpenFileDialog { Multiselect = true, Title = "Choisir un ou plusieurs fichiers" })
        {
            if (d.ShowDialog(this) == DialogResult.OK) Analyze(d.FileNames);
        }
    }

    void SetStatus(string t)
    {
        MethodInvoker m = delegate { drop.Text = t; };
        if (InvokeRequired) BeginInvoke(m); else m();
    }

    // ---------- ExifTool embarqué ----------

    string EnsureExif()
    {
        lock (gate)
        {
            if (exifExe != null && File.Exists(exifExe)) return exifExe;
            Assembly asm = Assembly.GetExecutingAssembly();
            string[] roots = {
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MetaDrop"),
                Path.Combine(Path.GetTempPath(), "MetaDrop")
            };
            Exception last = null;
            foreach (string root in roots)
            {
                try
                {
                    using (Stream rs = asm.GetManifestResourceStream("exiftool.zip"))
                    using (var zip = new ZipArchive(rs, ZipArchiveMode.Read))
                    {
                        string top = zip.Entries[0].FullName.Split('/')[0]; // ex. exiftool-13.68_64
                        string dir = Path.Combine(root, top);
                        // La variante "(-k)" attend une touche à la fin : on l'extrait sous le nom exiftool.exe.
                        string exe = Path.Combine(dir, "exiftool.exe");
                        if (!File.Exists(exe))
                        {
                            SetStatus("Préparation d'ExifTool (première utilisation)...");
                            string tmp = dir + ".tmp";
                            if (Directory.Exists(tmp)) Directory.Delete(tmp, true);
                            foreach (ZipArchiveEntry en in zip.Entries)
                            {
                                if (en.FullName.EndsWith("/")) continue;
                                string rel = en.FullName.Substring(top.Length + 1).Replace('/', '\\');
                                if (rel == "exiftool(-k).exe") rel = "exiftool.exe";
                                string dest = Path.Combine(tmp, rel);
                                Directory.CreateDirectory(Path.GetDirectoryName(dest));
                                en.ExtractToFile(dest, true);
                            }
                            if (Directory.Exists(dir)) Directory.Delete(dir, true);
                            Directory.Move(tmp, dir);
                            SetStatus("Déposez un ou plusieurs fichiers ici");
                        }
                        exifExe = exe;
                        return exe;
                    }
                }
                catch (Exception ex) { last = ex; }
            }
            throw new Exception("Impossible d'extraire ExifTool (dossier non inscriptible ?) : " + (last == null ? "" : last.Message));
        }
    }

    static string RunExif(string exe, string[] opts, string file)
    {
        return Encoding.UTF8.GetString(RunExifBytes(exe, opts, file));
    }

    static byte[] RunExifBytes(string exe, string[] opts, string file)
    {
        string argf = Path.Combine(Path.GetTempPath(), "metadrop_" + Guid.NewGuid().ToString("N") + ".txt");
        var sb = new StringBuilder();
        foreach (string o in opts) sb.Append(o).Append('\n');
        sb.Append(file).Append('\n');
        File.WriteAllText(argf, sb.ToString(), new UTF8Encoding(false));
        try
        {
            var psi = new ProcessStartInfo(exe, "-charset utf8 -charset filename=utf8 -@ \"" + argf + "\"")
            {
                UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardOutput = true, RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8, WorkingDirectory = Path.GetDirectoryName(exe)
            };
            using (var p = Process.Start(psi))
            {
                p.ErrorDataReceived += delegate { };
                p.BeginErrorReadLine();
                var ms = new MemoryStream();
                p.StandardOutput.BaseStream.CopyTo(ms);
                p.WaitForExit();
                return ms.ToArray();
            }
        }
        finally { try { File.Delete(argf); } catch { } }
    }

    // ---------- Analyse ----------

    void Analyze(string[] files)
    {
        if (busy) return;
        busy = true;
        btnPdf.Enabled = false;
        SetStatus("Analyse en cours...");
        ThreadPool.QueueUserWorkItem(delegate
        {
            string result = BuildReport(files);
            BeginInvoke((MethodInvoker)delegate
            {
                html = result;
                firstFile = files.Length > 0 ? files[0] : "";
                wb.DocumentText = result;
                btnPdf.Enabled = true;
                drop.Text = "Déposez un ou plusieurs fichiers ici";
                busy = false;
            });
        });
    }

    public string BuildReport(string[] files)
    {
        try
        {
            string exe = EnsureExif();
            var sb = new StringBuilder();
            sb.Append("<div class='noprint bar'>Filtrer : <input type='text' onkeyup='filt(this.value)' size='30'/></div>");
            foreach (string f in files) sb.Append(Section(exe, f));
            return Page(sb.ToString());
        }
        catch (Exception ex)
        {
            return Page("<p class='warn'>Erreur : " + H(ex.Message) + "</p>");
        }
    }

    static string H(string s) { return WebUtility.HtmlEncode(s ?? ""); }

    static readonly Regex Line = new Regex(@"^\[([^\]]+)\]\s+(\S+)\s*:\s?(.*)$", RegexOptions.Compiled);
    static readonly Regex Plain = new Regex(@"^(\S+)\s*:\s?(.*)$", RegexOptions.Compiled);

    static List<Entry> Parse(string output)
    {
        var list = new List<Entry>();
        foreach (string raw in output.Split('\n'))
        {
            string l = raw.TrimEnd('\r');
            Match m = Line.Match(l);
            if (!m.Success) continue;
            string v = m.Groups[3].Value.Trim();
            if (v.Length == 0) continue; // on ignore les valeurs vides
            list.Add(new Entry { Group = m.Groups[1].Value, Tag = m.Groups[2].Value, Value = v });
        }
        return list;
    }

    static string Section(string exe, string path)
    {
        var sb = new StringBuilder();
        try { path = Path.GetFullPath(path); } catch { }
        sb.Append("<h2>").Append(H(Path.GetFileName(path))).Append("</h2>");
        if (Directory.Exists(path))
            return sb.Append("<p class='warn'>Dossier ignoré : déposez des fichiers.</p>").ToString();
        if (!File.Exists(path))
            return sb.Append("<p class='warn'>Fichier introuvable.</p>").ToString();

        sb.Append("<div class='sub'>").Append(H(path)).Append(" &middot; ")
          .Append(FmtSize(new FileInfo(path).Length)).Append("</div>");

        List<Entry> es = Parse(RunExif(exe, new[] { "-a", "-u", "-G1", "-s", "-ee" }, path));
        // Coordonnées en degrés décimaux signés (second appel, sans -ee, plus rapide)
        string lat = null, lon = null, alt = null;
        foreach (string l in RunExif(exe, new[] { "-n", "-s", "-GPSLatitude", "-GPSLongitude", "-GPSAltitude" }, path).Split('\n'))
        {
            Match m = Plain.Match(l.TrimEnd('\r'));
            if (!m.Success) continue;
            string v = m.Groups[2].Value.Trim();
            if (m.Groups[1].Value == "GPSLatitude") lat = v;
            else if (m.Groups[1].Value == "GPSLongitude") lon = v;
            else if (m.Groups[1].Value == "GPSAltitude") alt = v;
        }
        if (lat == null || lon == null)
        {   // vidéos : ISO 6709 type +48.8584+002.2945/
            foreach (Entry e in es)
            {
                if (e.Tag == "GPSCoordinates" || e.Tag == "LocationInformation")
                {
                    Match m = Regex.Match(e.Value, @"([+-]\d+(?:\.\d+)?)([+-]\d+(?:\.\d+)?)");
                    if (m.Success) { lat = m.Groups[1].Value; lon = m.Groups[2].Value; break; }
                }
            }
        }

        sb.Append("<div class='box'><h3>Résumé</h3><table class='sum'><colgroup><col style='width:26%'/><col/></colgroup>");
        AddGroup(sb, "Auteur / propriétaire", es, new[] { "Creator", "Author", "Artist", "LastModifiedBy", "Company", "Manager", "OwnerName", "CameraOwnerName", "XPAuthor", "By-line", "Copyright", "Rights" });
        AddGroup(sb, "Appareil / logiciel", es, new[] { "Make", "Model", "LensModel", "SerialNumber", "BodySerialNumber", "Software", "Application", "CreatorTool", "Encoder", "AppVersion" });
        AddGroup(sb, "Dates", es, new[] { "DateTimeOriginal", "CreateDate", "ModifyDate", "MediaCreateDate", "MediaModifyDate", "TrackCreateDate", "ContentCreateDate", "FileCreateDate", "FileModifyDate", "FileAccessDate" });
        AddGroup(sb, "Document", es, new[] { "Title", "Subject", "Description", "Keywords", "Template", "RevisionNumber", "TotalEditTime", "Pages", "Words" });

        sb.Append("<tr><th colspan='2'>Géolocalisation</th></tr>");
        double dlat, dlon;
        if (lat != null && lon != null
            && double.TryParse(lat, NumberStyles.Float, CultureInfo.InvariantCulture, out dlat)
            && double.TryParse(lon, NumberStyles.Float, CultureInfo.InvariantCulture, out dlon))
        {
            string sl = dlat.ToString("F6", CultureInfo.InvariantCulture), so = dlon.ToString("F6", CultureInfo.InvariantCulture);
            sb.Append("<tr class='r'><td>Coordonnées</td><td><b>").Append(sl).Append(", ").Append(so).Append("</b></td></tr>");
            if (alt != null) sb.Append("<tr class='r'><td>Altitude</td><td>").Append(H(alt)).Append(" m</td></tr>");
            sb.Append("<tr class='r'><td>Carte</td><td><a href='https://www.openstreetmap.org/?mlat=").Append(sl).Append("&amp;mlon=").Append(so)
              .Append("#map=16/").Append(sl).Append("/").Append(so).Append("'>https://www.openstreetmap.org/?mlat=")
              .Append(sl).Append("&amp;mlon=").Append(so).Append("</a></td></tr>");
        }
        else sb.Append("<tr><td colspan='2' class='none'>Aucune position GPS trouvée.</td></tr>");
        sb.Append("</table>");

        // Avertissements
        var warns = new List<string>();
        foreach (Entry e in es)
        {
            if (e.Tag == "ThumbnailImage" || e.Tag == "PreviewImage" || e.Tag == "ThumbnailTIFF")
                { Add(warns, "Miniature/aperçu intégré (" + e.Tag + ") : peut montrer l'image avant recadrage."); }
            if (e.Tag == "UserComment" || e.Tag == "Comment")
                { Add(warns, "Commentaire présent (" + e.Tag + ")."); }
            if (e.Group.IndexOf("History", StringComparison.OrdinalIgnoreCase) >= 0 || e.Tag.StartsWith("History", StringComparison.OrdinalIgnoreCase))
                { Add(warns, "Historique de modifications présent (" + e.Group + ":" + e.Tag + ")."); }
            Match u = Regex.Match(e.Value, @"[A-Za-z]:\\Users\\([^\\]+)\\", RegexOptions.IgnoreCase);
            if (u.Success) Add(warns, "Nom d'utilisateur Windows exposé dans un chemin : " + u.Groups[1].Value + " (" + e.Tag + ").");
        }
        // Miniatures / aperçus intégrés : on les affiche (image en base64, donc aussi présente dans le PDF)
        var shown = new List<string>();
        bool head = false;
        foreach (Entry e in es)
        {
            if ((e.Tag != "ThumbnailImage" && e.Tag != "PreviewImage" && e.Tag != "JpgFromRaw") || shown.Contains(e.Tag)) continue;
            shown.Add(e.Tag);
            byte[] img = RunExifBytes(exe, new[] { "-b", "-" + e.Tag }, path);
            if (img.Length < 4 || img[0] != 0xFF || img[1] != 0xD8 || img.Length > 4 * 1024 * 1024) continue;
            if (!head) { sb.Append("<h3>Miniature / aperçu intégré</h3>"); head = true; }
            sb.Append("<div class='thumb'><div class='src'>").Append(H(e.Tag)).Append(" - ").Append(FmtSize(img.Length))
              .Append("</div><img src='data:image/jpeg;base64,").Append(Convert.ToBase64String(img)).Append("' alt='").Append(H(e.Tag)).Append("'/></div>");
        }
        if (warns.Count > 0)
        {
            sb.Append("<h3>Points d'attention</h3><ul class='warn'>");
            foreach (string w in warns) sb.Append("<li>").Append(H(w)).Append("</li>");
            sb.Append("</ul>");
        }
        sb.Append("</div>");

        // Toutes les métadonnées non vides, groupées
        sb.Append("<h3>Toutes les métadonnées non vides (").Append(es.Count).Append(")</h3>");
        if (es.Count == 0) { sb.Append("<p class='none'>Aucune métadonnée lisible.</p>"); return sb.ToString(); }
        var groups = new List<string>();
        foreach (Entry e in es) if (!groups.Contains(e.Group)) groups.Add(e.Group);
        sb.Append("<table class='all'><colgroup><col style='width:26%'/><col/></colgroup>");
        foreach (string g in groups)
        {
            sb.Append("<tr class='g'><th colspan='2'>").Append(H(g)).Append("</th></tr>");
            foreach (Entry e in es)
            {
                if (e.Group != g) continue;
                string v = e.Value.Length > 2000 ? e.Value.Substring(0, 2000) + "... (" + e.Value.Length + " caractères)" : e.Value;
                sb.Append("<tr class='r'><td>").Append(H(e.Tag)).Append("</td><td>").Append(H(v)).Append("</td></tr>");
            }
        }
        sb.Append("</table>");
        return sb.ToString();
    }

    static void Add(List<string> l, string s) { if (!l.Contains(s)) l.Add(s); }

    static void AddGroup(StringBuilder sb, string title, List<Entry> es, string[] tags)
    {
        var rows = new StringBuilder();
        foreach (string t in tags)
        {
            foreach (Entry e in es)
            {
                if (!string.Equals(e.Tag, t, StringComparison.OrdinalIgnoreCase) || e.Value.StartsWith("(Binary")) continue;
                rows.Append("<tr class='r'><td>").Append(H(t)).Append("</td><td>").Append(H(e.Value))
                    .Append(" <span class='src'>[").Append(H(e.Group)).Append("]</span></td></tr>");
                break;
            }
        }
        if (rows.Length == 0) return;
        sb.Append("<tr><th colspan='2'>").Append(H(title)).Append("</th></tr>").Append(rows);
    }

    static string FmtSize(long b)
    {
        if (b < 1024) return b + " o";
        if (b < 1048576) return (b / 1024.0).ToString("F1", CultureInfo.InvariantCulture) + " Ko";
        return (b / 1048576.0).ToString("F1", CultureInfo.InvariantCulture) + " Mo";
    }

    static string Page(string body)
    {
        return "<!DOCTYPE html><html><head><meta http-equiv='X-UA-Compatible' content='IE=edge'/><meta charset='utf-8'/><title>Rapport MetaDrop</title><style>"
            + "body{font:13px 'Segoe UI',Arial,sans-serif;margin:16px 24px;color:#222}"
            + "h1{font-size:20px;margin:0 0 4px}h2{font-size:17px;margin:26px 0 2px;border-bottom:2px solid #2d6cdf;padding-bottom:3px}"
            + "h3{font-size:14px;margin:14px 0 6px}.sub{color:#666;margin-bottom:8px;word-wrap:break-word}"
            + "table{border-collapse:collapse;width:100%;table-layout:fixed}"
            + "td,th{border:1px solid #d5d9e0;padding:3px 7px;text-align:left;vertical-align:top;word-wrap:break-word;word-break:break-all}"
            + "td:first-child{width:26%;font-weight:600;background:#fafbfc}th{background:#e8eefb;-webkit-print-color-adjust:exact}"
            + "tr.g th{background:#dde6f7}.box{background:#f6f8fc;border:1px solid #d5d9e0;padding:4px 12px 10px;margin:6px 0}"
            + ".thumb{margin:4px 0 8px}.thumb img{max-width:320px;max-height:320px;border:1px solid #bbb;background:#fff}"
            + ".src{color:#888;font-size:11px;font-weight:normal}.warn{color:#b00020}.none{color:#888}.bar{margin:4px 0 0}"
            + "@media print{.noprint{display:none}body{margin:0}tr{page-break-inside:avoid}h2{page-break-before:auto}}"
            + "</style><script>function filt(v){v=v.toLowerCase();var t=document.getElementsByTagName('tr');for(var i=0;i<t.length;i++){if(t[i].className=='r'){"
            + "var x=t[i].innerText||t[i].textContent;t[i].style.display=x.toLowerCase().indexOf(v)<0?'none':'';}}}</script></head><body>"
            + "<h1>MetaDrop - rapport de métadonnées</h1><div class='sub'>Généré le " + DateTime.Now.ToString("dd/MM/yyyy HH:mm") + "</div>"
            + body + "</body></html>";
    }

    // ---------- Export PDF ----------

    void ExportPdf()
    {
        string dir = firstFile.Length > 0 && File.Exists(firstFile) ? Path.GetDirectoryName(firstFile) : Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        string name = "rapport_" + (firstFile.Length > 0 ? Path.GetFileNameWithoutExtension(firstFile) : "metadonnees") + ".pdf";
        string target;
        using (var d = new SaveFileDialog { Filter = "PDF|*.pdf", FileName = name, InitialDirectory = dir })
        {
            if (d.ShowDialog(this) != DialogResult.OK) return;
            target = d.FileName;
        }
        string edge = FindEdge();
        string tmpHtml = Path.Combine(Path.GetTempPath(), "metadrop_" + Guid.NewGuid().ToString("N") + ".html");
        File.WriteAllText(tmpHtml, html, new UTF8Encoding(true));
        if (edge == null)
        {
            MessageBox.Show(this, "Microsoft Edge est introuvable. Le rapport va s'ouvrir dans votre navigateur : utilisez Imprimer > Enregistrer au format PDF.", "MetaDrop");
            Process.Start(tmpHtml);
            return;
        }
        btnPdf.Enabled = false;
        SetStatus("Création du PDF...");
        ThreadPool.QueueUserWorkItem(delegate
        {
            bool ok = false;
            string profile = Path.Combine(Path.GetTempPath(), "metadrop_edge_" + Guid.NewGuid().ToString("N"));
            try
            {
                if (File.Exists(target)) File.Delete(target);
                var psi = new ProcessStartInfo(edge,
                    "--headless --disable-gpu --no-first-run --no-pdf-header-footer --print-to-pdf-no-header --user-data-dir=\"" + profile
                    + "\" --print-to-pdf=\"" + target + "\" \"" + new Uri(tmpHtml).AbsoluteUri + "\"")
                { UseShellExecute = false, CreateNoWindow = true };
                using (var p = Process.Start(psi))
                {
                    var sw = Stopwatch.StartNew();
                    while (!p.HasExited && sw.Elapsed.TotalSeconds < 60)
                    {
                        if (File.Exists(target) && new FileInfo(target).Length > 0) { Thread.Sleep(500); break; }
                        Thread.Sleep(200);
                    }
                    if (!p.HasExited) { try { p.Kill(); } catch { } }
                }
                ok = File.Exists(target) && new FileInfo(target).Length > 0;
            }
            catch { }
            try { File.Delete(tmpHtml); } catch { }
            try { Directory.Delete(profile, true); } catch { }
            BeginInvoke((MethodInvoker)delegate
            {
                btnPdf.Enabled = true;
                drop.Text = "Déposez un ou plusieurs fichiers ici";
                if (ok) { try { Process.Start(target); } catch { } }
                else MessageBox.Show(this, "La création du PDF a échoué.", "MetaDrop");
            });
        });
    }

    static string FindEdge()
    {
        foreach (string pf in new[] { Environment.GetEnvironmentVariable("ProgramFiles(x86)"), Environment.GetEnvironmentVariable("ProgramFiles") })
        {
            if (string.IsNullOrEmpty(pf)) continue;
            string p = Path.Combine(pf, @"Microsoft\Edge\Application\msedge.exe");
            if (File.Exists(p)) return p;
        }
        return null;
    }
}

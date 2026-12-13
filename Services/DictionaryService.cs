using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using SnapTrans.Models;

namespace SnapTrans.Services;

public class DictionaryService
{
    private readonly string _dictDir;
    private readonly string _vocabPath;
    private readonly string _metaPath;
    private readonly object _lock = new();

    // Multi-dictionary index: lowercase word -> entries across all imported dictionaries
    private readonly Dictionary<string, List<DictEntry>> _index = new(StringComparer.OrdinalIgnoreCase);
    private List<DictMetadata> _dictionaries = new();
    private List<VocabItem> _vocab = new();

    public IReadOnlyList<DictMetadata> Dictionaries => _dictionaries;
    public IReadOnlyList<VocabItem> Vocab => _vocab;
    public int TotalIndexedWords { get { lock (_lock) return _index.Count; } }

    public static IReadOnlyList<BuiltinDictInfo> BuiltinCatalog { get; } = new List<BuiltinDictInfo>
    {
        new() { Id = "cet4", Name = "大学英语四级核心词库 (CET-4)", Tag = "CET-4", GzFileName = "cet4.jsonl.gz", Description = "7,508 词 · 含英美音标、释义、常用短语与双语例句" },
        new() { Id = "cet6", Name = "大学英语六级核心词库 (CET-6)", Tag = "CET-6", GzFileName = "cet6.jsonl.gz", Description = "5,651 词 · 含英美音标、释义、常用短语与双语例句" },
        new() { Id = "kaoyan", Name = "考研英语完整词库 (KaoYan)", Tag = "考研", GzFileName = "kaoyan.jsonl.gz", Description = "9,602 词 · 含英美音标、释义、常用短语与双语例句" }
    };

    public bool IsBuiltinEnabled(string id)
    {
        lock (_lock) return _dictionaries.Any(d => d.IsBuiltin && d.BuiltinId.Equals(id, StringComparison.OrdinalIgnoreCase));
    }

    public Task<(int Count, string Message)> SetBuiltinDictionaryEnabledAsync(string id, bool enable)
    {
        return Task.Run(() =>
        {
            var info = BuiltinCatalog.FirstOrDefault(b => b.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
            if (info == null) return (0, "未找到对应内置词库");

            if (!enable)
            {
                DictMetadata? existing;
                lock (_lock) existing = _dictionaries.FirstOrDefault(d => d.IsBuiltin && d.BuiltinId.Equals(id, StringComparison.OrdinalIgnoreCase));
                if (existing != null) RemoveDictionary(existing.FileName);
                return (0, $"已停用内置词库「{info.Name}」");
            }

            if (IsBuiltinEnabled(id)) return (0, $"「{info.Name}」已处于启用状态");

            var gzPath = Path.Combine(AppContext.BaseDirectory, "Dictionaries", info.GzFileName);
            if (!File.Exists(gzPath))
                return (0, $"未找到内置词库包：{info.GzFileName}");

            var entries = ParseGzipJsonl(gzPath, info.Name, info.Tag);
            if (entries.Count == 0) return (0, "内置词库解析失败");

            var safeFileName = $"builtin_pkg_{info.Id}.json";
            var destPath = Path.Combine(_dictDir, safeFileName);
            File.WriteAllText(destPath, JsonSerializer.Serialize(entries));

            var meta = new DictMetadata
            {
                Name = info.Name,
                FileName = safeFileName,
                DefaultTag = info.Tag,
                WordCount = entries.Count,
                IsBuiltin = true,
                BuiltinId = info.Id,
                ImportedAt = DateTime.Now
            };
            lock (_lock)
            {
                _dictionaries.Add(meta);
                IndexEntriesLocked(entries);
                SaveMeta();
            }
            DictionariesChanged?.Invoke();
            return (entries.Count, $"✅ 已启用「{info.Name}」（{entries.Count:N0} 词）");
        });
    }

    private List<DictEntry> ParseGzipJsonl(string gzPath, string dictName, string defaultTag)
    {
        using var fs = File.OpenRead(gzPath);
        using var gz = new GZipStream(fs, CompressionMode.Decompress);
        using var sr = new StreamReader(gz, Encoding.UTF8);
        var content = sr.ReadToEnd();
        return ParseJsonDictionary(content, dictName, defaultTag);
    }

    public event Action? VocabChanged;
    public event Action? DictionariesChanged;

    public DictionaryService()
    {
        _dictDir = Path.Combine(SettingsService.DataDir, "dictionaries");
        _vocabPath = Path.Combine(SettingsService.DataDir, "vocab.json");
        _metaPath = Path.Combine(SettingsService.DataDir, "dictionaries_meta.json");
        Directory.CreateDirectory(_dictDir);

        LoadVocab();
        LoadAllDictionaries();
    }

    private void LoadAllDictionaries()
    {
        lock (_lock)
        {
            _index.Clear();
            _dictionaries.Clear();

            if (File.Exists(_metaPath))
            {
                try
                {
                    var loaded = JsonSerializer.Deserialize<List<DictMetadata>>(File.ReadAllText(_metaPath));
                    if (loaded != null) _dictionaries = loaded;
                }
                catch { }
            }

            // Upgrade or seed built-in rich starter dictionary
            var starterFile = Path.Combine(_dictDir, "builtin_starter_v2.json");
            if (!File.Exists(starterFile))
            {
                CreateStarterDictionary(starterFile);
                _dictionaries.RemoveAll(d => d.FileName == "builtin_starter.json");
                if (!_dictionaries.Any(d => d.FileName == "builtin_starter_v2.json"))
                {
                    _dictionaries.Insert(0, new DictMetadata
                    {
                        Name = "内置精选（软件+四六级/考研高频示例）",
                        FileName = "builtin_starter_v2.json",
                        DefaultTag = "内置精选",
                        WordCount = 0,
                        ImportedAt = DateTime.Now
                    });
                }
            }

            var validMetas = new List<DictMetadata>();
            foreach (var meta in _dictionaries)
            {
                var fullPath = Path.Combine(_dictDir, meta.FileName);
                if (!File.Exists(fullPath)) continue;
                try
                {
                    var entries = JsonSerializer.Deserialize<List<DictEntry>>(File.ReadAllText(fullPath));
                    if (entries != null)
                    {
                        meta.WordCount = entries.Count;
                        IndexEntriesLocked(entries);
                        validMetas.Add(meta);
                    }
                }
                catch { }
            }

            _dictionaries = validMetas;
            SaveMeta();
        }
    }

    private void IndexEntriesLocked(IEnumerable<DictEntry> entries)
    {
        foreach (var e in entries)
        {
            if (string.IsNullOrWhiteSpace(e.Word)) continue;
            var key = e.Word.Trim();
            if (!_index.TryGetValue(key, out var list))
            {
                list = new List<DictEntry>(2);
                _index[key] = list;
            }
            list.Add(e);
        }
    }

    private void SaveMeta()
    {
        try
        {
            File.WriteAllText(_metaPath, JsonSerializer.Serialize(_dictionaries, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch { }
    }

    public static string CleanWord(string raw)
    {
        return (raw ?? "").Trim().Trim('.', ',', ';', ':', '!', '?', '"', '\'', '(', ')', '[', ']', '{', '}', '<', '>', '/', '\\', '`', '*');
    }

    private List<DictEntry>? LookupListLocked(string w)
    {
        if (string.IsNullOrWhiteSpace(w)) return null;
        if (_index.TryGetValue(w, out var list)) return list;

        // Morphological fallbacks (plural / -ed / -ing / -er / -est)
        if (w.EndsWith("ies", StringComparison.OrdinalIgnoreCase) && w.Length > 4 &&
            _index.TryGetValue(w[..^3] + "y", out list)) return list;
        if (w.EndsWith("es", StringComparison.OrdinalIgnoreCase) && w.Length > 3 &&
            _index.TryGetValue(w[..^2], out list)) return list;
        if (w.EndsWith("s", StringComparison.OrdinalIgnoreCase) && w.Length > 3 &&
            _index.TryGetValue(w[..^1], out list)) return list;
        if (w.EndsWith("ied", StringComparison.OrdinalIgnoreCase) && w.Length > 4 &&
            _index.TryGetValue(w[..^3] + "y", out list)) return list;
        if (w.EndsWith("ed", StringComparison.OrdinalIgnoreCase) && w.Length > 4)
        {
            if (_index.TryGetValue(w[..^2], out list)) return list;
            if (_index.TryGetValue(w[..^1], out list)) return list;
        }
        if (w.EndsWith("ing", StringComparison.OrdinalIgnoreCase) && w.Length > 5)
        {
            if (_index.TryGetValue(w[..^3], out list)) return list;
            if (_index.TryGetValue(w[..^3] + "e", out list)) return list;
        }
        return null;
    }

    public bool HasWord(string word)
    {
        var w = CleanWord(word);
        if (w.Length < 2) return false;
        lock (_lock) return LookupListLocked(w) != null;
    }

    public DictEntry? Lookup(string word)
    {
        var w = CleanWord(word);
        lock (_lock)
        {
            var list = LookupListLocked(w);
            return list?.FirstOrDefault();
        }
    }

    public RichWordDetail? LookupRich(string word)
    {
        var w = CleanWord(word);
        if (string.IsNullOrWhiteSpace(w)) return null;

        List<DictEntry>? entries;
        lock (_lock)
        {
            entries = LookupListLocked(w)?.ToList();
        }
        if (entries == null || entries.Count == 0) return null;

        var detail = new RichWordDetail
        {
            Word = entries[0].Word
        };

        var seenTags = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seenDicts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seenMeanings = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seenPhrases = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seenSents = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var formsList = new List<string>();
        var synList = new List<string>();

        foreach (var e in entries)
        {
            if (string.IsNullOrWhiteSpace(detail.UsPhonetic) && !string.IsNullOrWhiteSpace(e.UsPhonetic))
                detail.UsPhonetic = e.UsPhonetic;
            if (string.IsNullOrWhiteSpace(detail.UkPhonetic) && !string.IsNullOrWhiteSpace(e.UkPhonetic))
                detail.UkPhonetic = e.UkPhonetic;
            if (string.IsNullOrWhiteSpace(detail.UsPhonetic) && !string.IsNullOrWhiteSpace(e.Phonetic))
                detail.UsPhonetic = e.Phonetic;

            if (!string.IsNullOrWhiteSpace(e.DictName) && seenDicts.Add(e.DictName))
                detail.SourceDicts.Add(e.DictName);

            if (!string.IsNullOrWhiteSpace(e.Tag))
            {
                foreach (var t in e.Tag.Split(new[] { '/', ',', ' ', '，', ';' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    var norm = NormalizeExamTag(t);
                    if (seenTags.Add(norm)) detail.Tags.Add(norm);
                }
            }

            // Parse meanings split by newline or semicolon
            if (!string.IsNullOrWhiteSpace(e.Translation))
            {
                foreach (var rawLine in e.Translation.Split(new[] { '\n', '；' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    var line = rawLine.Trim();
                    if (string.IsNullOrEmpty(line)) continue;
                    var m = Regex.Match(line, @"^([a-zA-Z]{1,5}\.)\s*(.+)$");
                    string pos = m.Success ? m.Groups[1].Value : "";
                    string meaning = m.Success ? m.Groups[2].Value.Trim() : line;
                    var key = $"{pos}:{meaning}";
                    if (seenMeanings.Add(key))
                        detail.Meanings.Add(new MeaningItem { Pos = pos, Meaning = meaning });
                }
            }

            foreach (var p in e.Phrases)
            {
                if (!string.IsNullOrWhiteSpace(p.Phrase) && seenPhrases.Add(p.Phrase))
                    detail.Phrases.Add(p);
            }
            foreach (var s in e.Sentences)
            {
                if (!string.IsNullOrWhiteSpace(s.English) && seenSents.Add(s.English))
                    detail.Sentences.Add(s);
            }
            if (!string.IsNullOrWhiteSpace(e.WordForms) && !formsList.Contains(e.WordForms))
                formsList.Add(e.WordForms);
            if (!string.IsNullOrWhiteSpace(e.Synonyms) && !synList.Contains(e.Synonyms))
                synList.Add(e.Synonyms);
        }

        detail.WordForms = string.Join(" · ", formsList);
        detail.Synonyms = string.Join("；", synList);
        detail.FlatTranslation = string.Join("\n", detail.Meanings.Select(m => string.IsNullOrEmpty(m.Pos) ? m.Meaning : $"{m.Pos} {m.Meaning}"));
        return detail;
    }

    public List<DictEntry> ExtractMatchedWords(string text, int maxCount = 14)
    {
        var results = new List<DictEntry>();
        if (string.IsNullOrWhiteSpace(text)) return results;

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var matches = Regex.Matches(text, @"\b[A-Za-z]{3,24}\b");
        lock (_lock)
        {
            foreach (Match m in matches)
            {
                var token = m.Value;
                if (!seen.Add(token)) continue;
                var list = LookupListLocked(token);
                if (list != null && list.Count > 0 && seen.Add("hit:" + list[0].Word))
                {
                    // Merge tags from all matched dictionaries into the badge entry
                    var allTags = list.SelectMany(x => (x.Tag ?? "").Split(new[] { '/', ',', ' ' }, StringSplitOptions.RemoveEmptyEntries))
                        .Select(NormalizeExamTag)
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .Take(3);
                    results.Add(new DictEntry
                    {
                        Word = list[0].Word,
                        Phonetic = list[0].UsPhonetic != "" ? list[0].UsPhonetic : list[0].Phonetic,
                        Translation = list[0].Translation,
                        Tag = string.Join("/", allTags),
                        DictName = list[0].DictName
                    });
                    if (results.Count >= maxCount) break;
                }
            }
        }
        return results;
    }

    public Task<(int ImportedCount, string Message)> ImportDictionaryFileAsync(string filePath, string dictName, string defaultTag)
    {
        return Task.Run(() => ImportDictionaryFile(filePath, dictName, defaultTag));
    }

    public (int ImportedCount, string Message) ImportDictionaryFile(string filePath, string dictName, string defaultTag)
    {
        if (!File.Exists(filePath)) return (0, "文件不存在");

        var finalDictName = string.IsNullOrWhiteSpace(dictName) ? Path.GetFileNameWithoutExtension(filePath) : dictName.Trim();
        var entries = new List<DictEntry>();
        var ext = Path.GetExtension(filePath).ToLowerInvariant();

        try
        {
            var content = File.ReadAllText(filePath, Encoding.UTF8);
            if (ext == ".json" || ext == ".jsonl")
            {
                entries = ParseJsonDictionary(content, finalDictName, defaultTag);
            }
            else if (ext == ".csv")
            {
                entries = ParseCsvDictionary(content, ',', finalDictName, defaultTag);
            }
            else if (ext == ".tsv")
            {
                entries = ParseCsvDictionary(content, '\t', finalDictName, defaultTag);
            }
            else
            {
                entries = ParseTxtDictionary(content, finalDictName, defaultTag);
            }
        }
        catch (Exception ex)
        {
            return (0, $"解析失败：{ex.Message}");
        }

        if (entries.Count == 0)
        {
            return (0, "未能识别出有效词条。支持格式：开源四六级/考研 JSON/JSONL、ECDICT CSV、普通 CSV/TSV、TXT。");
        }

        var safeFileName = $"dict_{DateTime.Now:yyyyMMddHHmmss}_{Guid.NewGuid().ToString("N")[..6]}.json";
        var destPath = Path.Combine(_dictDir, safeFileName);
        File.WriteAllText(destPath, JsonSerializer.Serialize(entries));

        var meta = new DictMetadata
        {
            Name = finalDictName,
            FileName = safeFileName,
            DefaultTag = defaultTag,
            WordCount = entries.Count,
            ImportedAt = DateTime.Now
        };

        lock (_lock)
        {
            _dictionaries.Add(meta);
            IndexEntriesLocked(entries);
            SaveMeta();
        }

        DictionariesChanged?.Invoke();
        return (entries.Count, $"✅ 成功导入「{meta.Name}」，共 {entries.Count:N0} 个词条（已含音标/短语/例句解析）！");
    }

    public void RemoveDictionary(string fileName)
    {
        lock (_lock)
        {
            var meta = _dictionaries.FirstOrDefault(d => d.FileName == fileName);
            if (meta == null) return;
            _dictionaries.Remove(meta);
            var fullPath = Path.Combine(_dictDir, fileName);
            if (File.Exists(fullPath)) File.Delete(fullPath);
            SaveMeta();
        }
        LoadAllDictionaries();
        DictionariesChanged?.Invoke();
    }

    private static string NormalizeExamTag(string raw)
    {
        return raw.Trim().ToLowerInvariant() switch
        {
            "cet4" or "cet-4" => "CET-4",
            "cet6" or "cet-6" => "CET-6",
            "ky" or "kaoyan" => "考研",
            "ielts" => "雅思",
            "toefl" => "托福",
            "gre" => "GRE",
            "gk" => "高考",
            "zk" => "中考",
            "tem4" => "专四",
            "tem8" => "专八",
            _ => raw.Trim()
        };
    }

    private static string ParseEcdictExchange(string exchange)
    {
        if (string.IsNullOrWhiteSpace(exchange)) return "";
        var parts = new List<string>();
        foreach (var item in exchange.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            var kv = item.Split(':');
            if (kv.Length != 2) continue;
            var label = kv[0] switch
            {
                "p" => "过去式",
                "d" => "过去分词",
                "i" => "现在分词",
                "3" => "第三人称单数",
                "s" => "复数",
                "r" => "比较级",
                "t" => "最高级",
                "0" => "原型",
                _ => ""
            };
            if (!string.IsNullOrEmpty(label))
                parts.Add($"{label}: {kv[1]}");
        }
        return string.Join(" · ", parts);
    }

    private List<DictEntry> ParseJsonDictionary(string content, string dictName, string defaultTag)
    {
        var list = new List<DictEntry>();
        var trimmed = content.Trim();

        if (trimmed.StartsWith("["))
        {
            using var doc = JsonDocument.Parse(trimmed);
            foreach (var elem in doc.RootElement.EnumerateArray())
            {
                var entry = ExtractJsonEntry(elem, dictName, defaultTag);
                if (entry != null) list.Add(entry);
            }
            return list;
        }

        if (trimmed.StartsWith("{"))
        {
            var lines = trimmed.Split('\n', StringSplitOptions.RemoveEmptyEntries);
            if (lines.Length > 1 && lines[0].Trim().EndsWith("}"))
            {
                foreach (var line in lines)
                {
                    var l = line.Trim();
                    if (string.IsNullOrEmpty(l)) continue;
                    try
                    {
                        using var doc = JsonDocument.Parse(l);
                        var entry = ExtractJsonEntry(doc.RootElement, dictName, defaultTag);
                        if (entry != null) list.Add(entry);
                    }
                    catch { }
                }
                if (list.Count > 0) return list;
            }

            using var mapDoc = JsonDocument.Parse(trimmed);
            foreach (var prop in mapDoc.RootElement.EnumerateObject())
            {
                if (prop.Value.ValueKind == JsonValueKind.String)
                {
                    list.Add(new DictEntry
                    {
                        Word = prop.Name.Trim(),
                        Translation = prop.Value.GetString()?.Trim() ?? "",
                        Tag = defaultTag,
                        DictName = dictName
                    });
                }
                else if (prop.Value.ValueKind == JsonValueKind.Object)
                {
                    var entry = ExtractJsonEntry(prop.Value, dictName, defaultTag, prop.Name);
                    if (entry != null) list.Add(entry);
                }
            }
        }
        return list;
    }

    private DictEntry? ExtractJsonEntry(JsonElement elem, string dictName, string defaultTag, string? fallbackWord = null)
    {
        if (elem.ValueKind != JsonValueKind.Object) return null;

        // Full parser for kajweb/dict CET-4 / CET-6 / KaoYan / IELTS / TOEFL rich JSON/JSONL!
        if (elem.TryGetProperty("headWord", out var hwProp))
        {
            var word = hwProp.GetString()?.Trim() ?? "";
            if (string.IsNullOrEmpty(word)) return null;

            var entry = new DictEntry
            {
                Word = word,
                Tag = defaultTag,
                DictName = dictName
            };

            if (elem.TryGetProperty("content", out var c1) &&
                c1.TryGetProperty("word", out var wObj) &&
                wObj.TryGetProperty("content", out var wc))
            {
                if (wc.TryGetProperty("usphone", out var usp) && !string.IsNullOrWhiteSpace(usp.GetString()))
                    entry.UsPhonetic = $"/{usp.GetString()}/";
                if (wc.TryGetProperty("ukphone", out var ukp) && !string.IsNullOrWhiteSpace(ukp.GetString()))
                    entry.UkPhonetic = $"/{ukp.GetString()}/";
                entry.Phonetic = !string.IsNullOrEmpty(entry.UsPhonetic) ? entry.UsPhonetic : entry.UkPhonetic;

                // Translations
                if (wc.TryGetProperty("trans", out var transArr) && transArr.ValueKind == JsonValueKind.Array)
                {
                    var parts = new List<string>();
                    foreach (var t in transArr.EnumerateArray())
                    {
                        var pos = t.TryGetProperty("pos", out var p) ? p.GetString() : "";
                        var cn = t.TryGetProperty("tranCn", out var tc) ? tc.GetString() : "";
                        if (!string.IsNullOrWhiteSpace(cn))
                            parts.Add(string.IsNullOrWhiteSpace(pos) ? cn : $"{pos}. {cn}");
                    }
                    entry.Translation = string.Join("\n", parts);
                }

                // Phrases (常用短语!)
                if (wc.TryGetProperty("phrase", out var phObj) &&
                    phObj.TryGetProperty("phrases", out var phArr) &&
                    phArr.ValueKind == JsonValueKind.Array)
                {
                    foreach (var p in phArr.EnumerateArray().Take(6))
                    {
                        var pc = p.TryGetProperty("pContent", out var c) ? c.GetString()?.Trim() : "";
                        var pcn = p.TryGetProperty("pCn", out var cn) ? cn.GetString()?.Trim() : "";
                        if (!string.IsNullOrWhiteSpace(pc) && !string.IsNullOrWhiteSpace(pcn))
                            entry.Phrases.Add(new PhraseItem { Phrase = pc, Translation = pcn });
                    }
                }

                // Example sentences (双语例句!)
                if (wc.TryGetProperty("sentence", out var sObj) &&
                    sObj.TryGetProperty("sentences", out var sArr) &&
                    sArr.ValueKind == JsonValueKind.Array)
                {
                    foreach (var s in sArr.EnumerateArray().Take(3))
                    {
                        var en = s.TryGetProperty("sContent", out var e) ? e.GetString()?.Trim() : "";
                        var cn = s.TryGetProperty("sCn", out var c) ? c.GetString()?.Trim() : "";
                        if (!string.IsNullOrWhiteSpace(en))
                            entry.Sentences.Add(new ExampleSentence { English = en, Chinese = cn ?? "" });
                    }
                }

                // Synonyms (同近义词!)
                if (wc.TryGetProperty("syno", out var syObj) &&
                    syObj.TryGetProperty("synos", out var syArr) &&
                    syArr.ValueKind == JsonValueKind.Array)
                {
                    var syns = new List<string>();
                    foreach (var sy in syArr.EnumerateArray().Take(3))
                    {
                        if (sy.TryGetProperty("hwds", out var hwds) && hwds.ValueKind == JsonValueKind.Array)
                        {
                            var words = hwds.EnumerateArray()
                                .Select(h => h.TryGetProperty("w", out var wp) ? wp.GetString() : "")
                                .Where(x => !string.IsNullOrWhiteSpace(x));
                            syns.AddRange(words!);
                        }
                    }
                    entry.Synonyms = string.Join(", ", syns.Distinct().Take(8));
                }

                // Related word forms (同根词!)
                if (wc.TryGetProperty("relWord", out var rwObj) &&
                    rwObj.TryGetProperty("rels", out var rwArr) &&
                    rwArr.ValueKind == JsonValueKind.Array)
                {
                    var rels = new List<string>();
                    foreach (var r in rwArr.EnumerateArray().Take(4))
                    {
                        var pos = r.TryGetProperty("pos", out var p) ? p.GetString() : "";
                        if (r.TryGetProperty("words", out var wArr) && wArr.ValueKind == JsonValueKind.Array)
                        {
                            foreach (var rw in wArr.EnumerateArray().Take(2))
                            {
                                var hwd = rw.TryGetProperty("hwd", out var h) ? h.GetString() : "";
                                var rwTran = rw.TryGetProperty("tran", out var t) ? t.GetString()?.Trim() : "";
                                if (!string.IsNullOrWhiteSpace(hwd))
                                    rels.Add($"{pos}. {hwd} ({rwTran})");
                            }
                        }
                    }
                    entry.WordForms = string.Join(" · ", rels.Take(5));
                }
            }

            return string.IsNullOrWhiteSpace(entry.Translation) ? null : entry;
        }

        // Support KyleBing sentence JSONL format: { "word", "us", "uk", "translations": [{"translation","type"}], "phrases": [...], "sentences": [{"sentence","translation"}] }
        if (elem.TryGetProperty("word", out var kbWord) && kbWord.ValueKind == JsonValueKind.String &&
            elem.TryGetProperty("translations", out var kbTrans) && kbTrans.ValueKind == JsonValueKind.Array)
        {
            var word = kbWord.GetString()?.Trim() ?? "";
            if (string.IsNullOrEmpty(word)) return null;

            var entry = new DictEntry
            {
                Word = word,
                Tag = defaultTag,
                DictName = dictName
            };
            if (elem.TryGetProperty("us", out var us) && !string.IsNullOrWhiteSpace(us.GetString()))
                entry.UsPhonetic = $"/{us.GetString()}/";
            if (elem.TryGetProperty("uk", out var uk) && !string.IsNullOrWhiteSpace(uk.GetString()))
                entry.UkPhonetic = $"/{uk.GetString()}/";
            entry.Phonetic = !string.IsNullOrEmpty(entry.UsPhonetic) ? entry.UsPhonetic : entry.UkPhonetic;

            var parts = new List<string>();
            foreach (var t in kbTrans.EnumerateArray())
            {
                var type = t.TryGetProperty("type", out var tp) ? tp.GetString()?.Trim() : "";
                var trVal = t.TryGetProperty("translation", out var tv) ? tv.GetString()?.Trim() : "";
                if (!string.IsNullOrWhiteSpace(trVal))
                    parts.Add(string.IsNullOrWhiteSpace(type) ? trVal : $"{type}. {trVal}");
            }
            entry.Translation = string.Join("\n", parts);

            if (elem.TryGetProperty("phrases", out var phArr) && phArr.ValueKind == JsonValueKind.Array)
            {
                foreach (var p in phArr.EnumerateArray().Take(6))
                {
                    var kbPh = p.TryGetProperty("phrase", out var p1) ? p1.GetString()?.Trim() : "";
                    var trVal = p.TryGetProperty("translation", out var p2) ? p2.GetString()?.Trim() : "";
                    if (!string.IsNullOrWhiteSpace(kbPh) && !string.IsNullOrWhiteSpace(trVal))
                        entry.Phrases.Add(new PhraseItem { Phrase = kbPh, Translation = trVal });
                }
            }

            if (elem.TryGetProperty("sentences", out var sArr) && sArr.ValueKind == JsonValueKind.Array)
            {
                foreach (var s in sArr.EnumerateArray().Take(3))
                {
                    var en = s.TryGetProperty("sentence", out var s1) ? s1.GetString()?.Trim() : "";
                    var cn = s.TryGetProperty("translation", out var s2) ? s2.GetString()?.Trim() : "";
                    if (!string.IsNullOrWhiteSpace(en))
                        entry.Sentences.Add(new ExampleSentence { English = en, Chinese = cn ?? "" });
                }
            }

            return string.IsNullOrWhiteSpace(entry.Translation) ? null : entry;
        }

        // Generic JSON dictionary format
        string GetAny(params string[] keys)
        {
            foreach (var k in keys)
            {
                if (elem.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String)
                    return v.GetString()?.Trim() ?? "";
            }
            return "";
        }

        var w = GetAny("word", "Word", "name", "en", "english", "term");
        if (string.IsNullOrEmpty(w)) w = fallbackWord ?? "";

        var tr = GetAny("translation", "Translation", "trans", "meaning", "definition", "cn", "zh", "chinese", "explain");
        if (string.IsNullOrEmpty(tr) && elem.TryGetProperty("trans", out var trArr) && trArr.ValueKind == JsonValueKind.Array)
        {
            tr = string.Join("\n", trArr.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()));
        }
        if (string.IsNullOrWhiteSpace(w) || string.IsNullOrWhiteSpace(tr)) return null;

        var ph = GetAny("phonetic", "Phonetic", "usphone", "ukphone", "ipa");
        var tag = GetAny("tag", "Tag", "level", "category");
        if (string.IsNullOrEmpty(tag)) tag = defaultTag;

        var gen = new DictEntry
        {
            Word = w,
            Phonetic = ph,
            UsPhonetic = ph,
            Translation = tr.Replace("\\n", "\n"),
            Tag = tag,
            DictName = dictName,
            WordForms = GetAny("exchange", "forms", "wordForms"),
            Synonyms = GetAny("synonyms", "syno")
        };

        if (elem.TryGetProperty("phrases", out var pArr) && pArr.ValueKind == JsonValueKind.Array)
        {
            foreach (var p in pArr.EnumerateArray().Take(6))
            {
                if (p.ValueKind == JsonValueKind.Object)
                {
                    var phStr = p.TryGetProperty("phrase", out var a) ? a.GetString() : "";
                    var trStr = p.TryGetProperty("translation", out var b) ? b.GetString() : (p.TryGetProperty("cn", out var c) ? c.GetString() : "");
                    if (!string.IsNullOrWhiteSpace(phStr))
                        gen.Phrases.Add(new PhraseItem { Phrase = phStr!, Translation = trStr ?? "" });
                }
            }
        }
        return gen;
    }

    private List<DictEntry> ParseCsvDictionary(string content, char sep, string dictName, string defaultTag)
    {
        var list = new List<DictEntry>();
        var lines = content.Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries);
        if (lines.Length == 0) return list;

        var header = SplitCsvLine(lines[0], sep).Select(h => h.Trim().ToLowerInvariant()).ToList();
        bool isEcdict = header.Contains("word") && header.Contains("translation") && (header.Contains("exchange") || header.Contains("collins") || header.Contains("bnc"));

        int startIdx = header.FirstOrDefault() == "word" ? 1 : 0;
        int idxWord = isEcdict ? header.IndexOf("word") : 0;
        int idxPhonetic = isEcdict ? header.IndexOf("phonetic") : -1;
        int idxTrans = isEcdict ? header.IndexOf("translation") : -1;
        int idxTag = isEcdict ? header.IndexOf("tag") : -1;
        int idxExchange = isEcdict ? header.IndexOf("exchange") : -1;

        for (int i = startIdx; i < lines.Length; i++)
        {
            var cols = SplitCsvLine(lines[i], sep);
            if (cols.Count < 2) continue;

            if (isEcdict)
            {
                string word = idxWord >= 0 && idxWord < cols.Count ? cols[idxWord].Trim() : "";
                string trans = idxTrans >= 0 && idxTrans < cols.Count ? cols[idxTrans].Replace("\\n", "\n").Trim() : "";
                if (string.IsNullOrWhiteSpace(word) || string.IsNullOrWhiteSpace(trans)) continue;

                string ph = idxPhonetic >= 0 && idxPhonetic < cols.Count ? cols[idxPhonetic].Trim() : "";
                if (!string.IsNullOrEmpty(ph) && !ph.StartsWith("/")) ph = $"/{ph}/";

                string rawTag = idxTag >= 0 && idxTag < cols.Count ? cols[idxTag].Trim() : "";
                var tags = rawTag.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(NormalizeExamTag).ToList();
                if (tags.Count == 0 && !string.IsNullOrWhiteSpace(defaultTag)) tags.Add(defaultTag);

                string ex = idxExchange >= 0 && idxExchange < cols.Count ? ParseEcdictExchange(cols[idxExchange]) : "";

                list.Add(new DictEntry
                {
                    Word = word,
                    Phonetic = ph,
                    UsPhonetic = ph,
                    Translation = trans,
                    Tag = string.Join("/", tags),
                    WordForms = ex,
                    DictName = dictName
                });
                continue;
            }

            // Generic CSV
            string w = cols[0].Trim();
            string phonetic = "";
            string translation;
            string tag = defaultTag;

            if (cols.Count >= 4)
            {
                phonetic = cols[1].Trim();
                translation = cols[2].Replace("\\n", "\n").Trim();
                if (!string.IsNullOrWhiteSpace(cols[3])) tag = cols[3].Trim();
            }
            else if (cols.Count == 3)
            {
                if (cols[1].Contains('/') || cols[1].Contains('[') || cols[1].Contains('ˈ') || cols[1].Contains('ə'))
                {
                    phonetic = cols[1].Trim();
                    translation = cols[2].Replace("\\n", "\n").Trim();
                }
                else
                {
                    translation = cols[1].Replace("\\n", "\n").Trim();
                    if (!string.IsNullOrWhiteSpace(cols[2])) tag = cols[2].Trim();
                }
            }
            else
            {
                translation = cols[1].Replace("\\n", "\n").Trim();
            }

            if (!string.IsNullOrWhiteSpace(w) && !string.IsNullOrWhiteSpace(translation))
            {
                list.Add(new DictEntry
                {
                    Word = w,
                    Phonetic = phonetic,
                    UsPhonetic = phonetic,
                    Translation = translation,
                    Tag = tag,
                    DictName = dictName
                });
            }
        }
        return list;
    }

    private static List<string> SplitCsvLine(string line, char sep)
    {
        var result = new List<string>();
        var sb = new StringBuilder();
        bool inQuotes = false;
        for (int i = 0; i < line.Length; i++)
        {
            char c = line[i];
            if (c == '"')
            {
                if (inQuotes && i + 1 < line.Length && line[i + 1] == '"') { sb.Append('"'); i++; }
                else inQuotes = !inQuotes;
            }
            else if (c == sep && !inQuotes)
            {
                result.Add(sb.ToString());
                sb.Clear();
            }
            else sb.Append(c);
        }
        result.Add(sb.ToString());
        return result;
    }

    private List<DictEntry> ParseTxtDictionary(string content, string dictName, string defaultTag)
    {
        var list = new List<DictEntry>();
        var lines = content.Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries);
        foreach (var raw in lines)
        {
            var line = raw.Trim();
            if (string.IsNullOrEmpty(line) || line.StartsWith("#")) continue;

            if (line.Contains('\t'))
            {
                var parts = line.Split('\t', StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length >= 2)
                {
                    list.Add(new DictEntry
                    {
                        Word = parts[0].Trim(),
                        Phonetic = parts.Length >= 3 ? parts[1].Trim() : "",
                        UsPhonetic = parts.Length >= 3 ? parts[1].Trim() : "",
                        Translation = parts.Length >= 3 ? parts[2].Trim() : parts[1].Trim(),
                        Tag = defaultTag,
                        DictName = dictName
                    });
                }
                continue;
            }

            var m = Regex.Match(line, @"^([A-Za-z][A-Za-z\-\s']{0,30}?)\s+(\[[^\]]+\]|/[^/]+/)\s+(.+)$");
            if (m.Success)
            {
                list.Add(new DictEntry
                {
                    Word = m.Groups[1].Value.Trim(),
                    Phonetic = m.Groups[2].Value.Trim(),
                    UsPhonetic = m.Groups[2].Value.Trim(),
                    Translation = m.Groups[3].Value.Trim(),
                    Tag = defaultTag,
                    DictName = dictName
                });
                continue;
            }

            var m2 = Regex.Match(line, @"^([A-Za-z][A-Za-z\-']{0,30})\s+(.+)$");
            if (m2.Success)
            {
                list.Add(new DictEntry
                {
                    Word = m2.Groups[1].Value.Trim(),
                    Translation = m2.Groups[2].Value.Trim(),
                    Tag = defaultTag,
                    DictName = dictName
                });
            }
        }
        return list;
    }

    // ===== Vocab Book =====
    private void LoadVocab()
    {
        try
        {
            if (File.Exists(_vocabPath))
            {
                var loaded = JsonSerializer.Deserialize<List<VocabItem>>(File.ReadAllText(_vocabPath));
                if (loaded != null) _vocab = loaded;
            }
        }
        catch { }
    }

    public void SaveVocab()
    {
        try
        {
            File.WriteAllText(_vocabPath, JsonSerializer.Serialize(_vocab, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch { }
        VocabChanged?.Invoke();
    }

    public VocabItem AddOrUpdateVocab(string word, string phonetic, string translation, string context = "", string tag = "", string phrasesSummary = "")
    {
        word = word.Trim();
        var existing = _vocab.FirstOrDefault(v => v.Word.Equals(word, StringComparison.OrdinalIgnoreCase));
        if (existing != null)
        {
            existing.QueryCount++;
            existing.LastSeenAt = DateTime.Now;
            if (string.IsNullOrWhiteSpace(existing.Phonetic) && !string.IsNullOrWhiteSpace(phonetic))
                existing.Phonetic = phonetic;
            if (!string.IsNullOrWhiteSpace(translation))
                existing.Translation = translation;
            if (!string.IsNullOrWhiteSpace(phrasesSummary))
                existing.PhrasesSummary = phrasesSummary;
            if (!string.IsNullOrWhiteSpace(context) && string.IsNullOrWhiteSpace(existing.Context))
                existing.Context = context.Length > 160 ? context[..160] + "..." : context;
            if (string.IsNullOrWhiteSpace(existing.Tag) && !string.IsNullOrWhiteSpace(tag))
                existing.Tag = tag;
            SaveVocab();
            return existing;
        }

        var dictHit = LookupRich(word);
        var item = new VocabItem
        {
            Word = word,
            Phonetic = !string.IsNullOrWhiteSpace(phonetic) ? phonetic : (dictHit?.UsPhonetic ?? ""),
            Translation = !string.IsNullOrWhiteSpace(translation) ? translation : (dictHit?.FlatTranslation ?? ""),
            PhrasesSummary = !string.IsNullOrWhiteSpace(phrasesSummary)
                ? phrasesSummary
                : (dictHit != null ? string.Join("；", dictHit.Phrases.Take(2).Select(p => $"{p.Phrase}({p.Translation})")) : ""),
            Context = context.Length > 160 ? context[..160] + "..." : context,
            Tag = !string.IsNullOrWhiteSpace(tag) ? tag : (dictHit != null && dictHit.Tags.Count > 0 ? string.Join("/", dictHit.Tags.Take(2)) : "生词"),
            QueryCount = 1,
            Mastered = false,
            AddedAt = DateTime.Now,
            LastSeenAt = DateTime.Now
        };
        _vocab.Insert(0, item);
        SaveVocab();
        return item;
    }

    public void ToggleMastered(string word)
    {
        var item = _vocab.FirstOrDefault(v => v.Word.Equals(word, StringComparison.OrdinalIgnoreCase));
        if (item != null)
        {
            item.Mastered = !item.Mastered;
            SaveVocab();
        }
    }

    public void RemoveVocab(string word)
    {
        _vocab.RemoveAll(v => v.Word.Equals(word, StringComparison.OrdinalIgnoreCase));
        SaveVocab();
    }

    private static void CreateStarterDictionary(string path)
    {
        var starter = new List<DictEntry>
        {
            new()
            {
                Word = "archive", UsPhonetic = "/ˈɑːrkaɪv/", UkPhonetic = "/ˈɑːkaɪv/", Phonetic = "/ˈɑːrkaɪv/",
                Translation = "v. 归档，将……存档\nn. 档案馆，档案文件",
                Tag = "CET-6/考研/软件", DictName = "内置精选",
                WordForms = "过去式: archived · 现在分词: archiving · 复数: archives",
                Synonyms = "store, record, repository, chronicle",
                Phrases = new()
                {
                    new() { Phrase = "archive file", Translation = "归档文件 / 压缩包" },
                    new() { Phrase = "archive conversation", Translation = "归档对话" },
                    new() { Phrase = "in the archives", Translation = "在档案馆中 / 已存档" }
                },
                Sentences = new()
                {
                    new() { English = "You can archive old conversations to keep your sidebar clean.", Chinese = "你可以归档旧对话，以保持侧边栏整洁。" }
                }
            },
            new()
            {
                Word = "configure", UsPhonetic = "/kənˈfɪɡjər/", UkPhonetic = "/kənˈfɪɡə(r)/", Phonetic = "/kənˈfɪɡjər/",
                Translation = "v. 配置，设定（计算机系统或软件）",
                Tag = "CET-6/考研/软件", DictName = "内置精选",
                WordForms = "名词: configuration · 过去式: configured · 现在分词: configuring",
                Synonyms = "set up, customize, arrange, adjust",
                Phrases = new()
                {
                    new() { Phrase = "configure settings", Translation = "配置设置" },
                    new() { Phrase = "auto-configure", Translation = "自动配置" }
                },
                Sentences = new()
                {
                    new() { English = "Configure your global shortcuts in the settings panel.", Chinese = "在设置面板中配置你的全局快捷键。" }
                }
            },
            new()
            {
                Word = "permission", UsPhonetic = "/pərˈmɪʃn/", UkPhonetic = "/pəˈmɪʃn/", Phonetic = "/pərˈmɪʃn/",
                Translation = "n. 权限；允许，许可，批准",
                Tag = "CET-4/考研", DictName = "内置精选",
                WordForms = "动词: permit · 形容词: permissible",
                Synonyms = "authorization, approval, consent, access",
                Phrases = new()
                {
                    new() { Phrase = "grant permission", Translation = "授予权限 / 给予许可" },
                    new() { Phrase = "permission denied", Translation = "权限被拒绝" },
                    new() { Phrase = "without permission", Translation = "未经允许" }
                },
                Sentences = new()
                {
                    new() { English = "Administrator permission is required to modify system settings.", Chinese = "修改系统设置需要管理员权限。" }
                }
            },
            new()
            {
                Word = "extension", UsPhonetic = "/ɪkˈstenʃn/", UkPhonetic = "/ɪkˈstenʃn/", Phonetic = "/ɪkˈstenʃn/",
                Translation = "n. 扩展插件；文件扩展名；延伸，延期",
                Tag = "CET-4/考研/软件", DictName = "内置精选",
                WordForms = "动词: extend · 形容词: extensive",
                Synonyms = "plugin, add-on, expansion, prolongation",
                Phrases = new()
                {
                    new() { Phrase = "file extension", Translation = "文件扩展名" },
                    new() { Phrase = "browser extension", Translation = "浏览器扩展插件" },
                    new() { Phrase = "by extension", Translation = "推而广之，以此类推" }
                },
                Sentences = new()
                {
                    new() { English = "Install language extensions from the marketplace.", Chinese = "从应用市场安装语言扩展插件。" }
                }
            },
            new()
            {
                Word = "preference", UsPhonetic = "/ˈprefrəns/", UkPhonetic = "/ˈprefrəns/", Phonetic = "/ˈprefrəns/",
                Translation = "n. 偏好设置；偏爱，优先权",
                Tag = "CET-4/考研", DictName = "内置精选",
                WordForms = "动词: prefer · 形容词: preferable",
                Synonyms = "option, setting, favor, priority",
                Phrases = new()
                {
                    new() { Phrase = "system preferences", Translation = "系统偏好设置" },
                    new() { Phrase = "in preference to", Translation = "优先于，而不是" },
                    new() { Phrase = "personal preference", Translation = "个人偏好" }
                },
                Sentences = new()
                {
                    new() { English = "Your preferences are automatically saved locally.", Chinese = "你的偏好设置会自动保存在本地。" }
                }
            },
            new()
            {
                Word = "synchronize", UsPhonetic = "/ˈsɪŋkrənaɪz/", UkPhonetic = "/ˈsɪŋkrənaɪz/", Phonetic = "/ˈsɪŋkrənaɪz/",
                Translation = "v. 同步，使同步；同时发生",
                Tag = "CET-6/考研", DictName = "内置精选",
                WordForms = "名词: synchronization · 形容词: synchronous",
                Synonyms = "sync, coordinate, align, harmonize",
                Phrases = new()
                {
                    new() { Phrase = "synchronize data", Translation = "同步数据" },
                    new() { Phrase = "in sync with", Translation = "与……保持同步" }
                }
            },
            new()
            {
                Word = "repository", UsPhonetic = "/rɪˈpɑːzətɔːri/", UkPhonetic = "/rɪˈpɒzətri/", Phonetic = "/rɪˈpɑːzətɔːri/",
                Translation = "n. 代码仓库；资料库，储藏室",
                Tag = "考研/软件", DictName = "内置精选",
                Phrases = new()
                {
                    new() { Phrase = "Git repository", Translation = "Git 代码仓库" },
                    new() { Phrase = "open-source repository", Translation = "开源项目仓库" }
                }
            },
            new()
            {
                Word = "authentication", UsPhonetic = "/ɔːˌθentɪˈkeɪʃn/", UkPhonetic = "/ɔːˌθentɪˈkeɪʃn/", Phonetic = "/ɔːˌθentɪˈkeɪʃn/",
                Translation = "n. 身份验证，认证，鉴定",
                Tag = "考研/软件", DictName = "内置精选",
                WordForms = "动词: authenticate · 形容词: authentic",
                Phrases = new()
                {
                    new() { Phrase = "two-factor authentication", Translation = "双因素身份验证 (2FA)" },
                    new() { Phrase = "authentication failed", Translation = "身份验证失败" }
                }
            },
            new()
            {
                Word = "workspace", UsPhonetic = "/ˈwɜːrkspeɪs/", Phonetic = "/ˈwɜːrkspeɪs/",
                Translation = "n. 工作区，工作空间", Tag = "软件常用", DictName = "内置精选",
                Phrases = new() { new() { Phrase = "active workspace", Translation = "当前活动工作区" } }
            },
            new()
            {
                Word = "shortcut", UsPhonetic = "/ˈʃɔːrtkʌt/", Phonetic = "/ˈʃɔːrtkʌt/",
                Translation = "n. 快捷键；捷径，近路", Tag = "CET-6/软件", DictName = "内置精选",
                Phrases = new()
                {
                    new() { Phrase = "keyboard shortcut", Translation = "键盘快捷键" },
                    new() { Phrase = "take a shortcut", Translation = "走捷径" }
                }
            },
            new()
            {
                Word = "terminal", UsPhonetic = "/ˈtɜːrmɪnl/", Phonetic = "/ˈtɜːrmɪnl/",
                Translation = "n. 终端，命令行窗口；终点站\nadj. 末端的，终点的", Tag = "CET-4/考研", DictName = "内置精选",
                Phrases = new() { new() { Phrase = "integrated terminal", Translation = "集成终端" } }
            },
            new()
            {
                Word = "deprecated", UsPhonetic = "/ˈdeprəkeɪtɪd/", Phonetic = "/ˈdeprəkeɪtɪd/",
                Translation = "adj. 已弃用的，不推荐使用的", Tag = "软件常用", DictName = "内置精选",
                WordForms = "动词: deprecate · 名词: deprecation"
            },
            new()
            {
                Word = "override", UsPhonetic = "/ˌoʊvərˈraɪd/", Phonetic = "/ˌoʊvərˈraɪd/",
                Translation = "v. 覆盖，重写；推翻，凌驾于", Tag = "CET-6/软件", DictName = "内置精选",
                WordForms = "过去式: overrode · 过去分词: overridden"
            },
            new()
            {
                Word = "implement", UsPhonetic = "/ˈɪmplɪment/", Phonetic = "/ˈɪmplɪment/",
                Translation = "v. 实现，执行，实施\nn. 工具，器具", Tag = "CET-4/考研", DictName = "内置精选",
                WordForms = "名词: implementation",
                Phrases = new() { new() { Phrase = "implement a feature", Translation = "实现一项功能" } }
            },
            new()
            {
                Word = "diagnostic", UsPhonetic = "/ˌdaɪəɡˈnɑːstɪk/", Phonetic = "/ˌdaɪəɡˈnɑːstɪk/",
                Translation = "adj. 诊断的，判断的\nn. 诊断程序，诊断信息", Tag = "CET-6/考研", DictName = "内置精选"
            },
            new()
            {
                Word = "conflict", UsPhonetic = "/ˈkɑːnflɪkt/", Phonetic = "/ˈkɑːnflɪkt/",
                Translation = "n. 冲突，矛盾\nv. 冲突，抵触", Tag = "CET-4/考研", DictName = "内置精选",
                Phrases = new()
                {
                    new() { Phrase = "resolve a conflict", Translation = "解决冲突" },
                    new() { Phrase = "in conflict with", Translation = "与……冲突" }
                }
            },
            new()
            {
                Word = "discard", UsPhonetic = "/dɪˈskɑːrd/", Phonetic = "/dɪˈskɑːrd/",
                Translation = "v. 丢弃，放弃（更改）", Tag = "CET-4/考研", DictName = "内置精选",
                Phrases = new() { new() { Phrase = "discard changes", Translation = "放弃更改" } }
            },
            new()
            {
                Word = "threshold", UsPhonetic = "/ˈθreʃhoʊld/", Phonetic = "/ˈθreʃhoʊld/",
                Translation = "n. 阈值，临界值；门槛，开端", Tag = "CET-6/考研", DictName = "内置精选"
            },
            new()
            {
                Word = "redundant", UsPhonetic = "/rɪˈdʌndənt/", Phonetic = "/rɪˈdʌndənt/",
                Translation = "adj. 多余的，冗余的；被裁员的", Tag = "CET-6/考研", DictName = "内置精选"
            },
            new()
            {
                Word = "arbitrary", UsPhonetic = "/ˈɑːrbɪtreri/", Phonetic = "/ˈɑːrbɪtreri/",
                Translation = "adj. 任意的，武断的，专横的", Tag = "CET-6/考研", DictName = "内置精选"
            }
        };
        File.WriteAllText(path, JsonSerializer.Serialize(starter, new JsonSerializerOptions { WriteIndented = true }));
    }
}

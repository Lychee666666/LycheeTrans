using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using SnapTrans.Models;

namespace SnapTrans.Services;

public class TranslateService
{
    private readonly HttpClient _http;
    private readonly SettingsService _settings;
    private readonly DictionaryService _dict;
    private readonly ConcurrentDictionary<string, TranslationResult> _cache = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, RichWordDetail> _wordCache = new(StringComparer.OrdinalIgnoreCase);

    public TranslateService(SettingsService settings, DictionaryService dict)
    {
        _settings = settings;
        _dict = dict;
        _dict.DictionariesChanged += ClearCaches;

        var handler = new SocketsHttpHandler
        {
            PooledConnectionLifetime = TimeSpan.FromMinutes(10),
            PooledConnectionIdleTimeout = TimeSpan.FromMinutes(5),
            MaxConnectionsPerServer = 8
        };
        _http = new HttpClient(handler)
        {
            Timeout = TimeSpan.FromSeconds(8)
        };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36");

        _ = Task.Run(async () =>
        {
            try
            {
                await _http.GetAsync("https://dict.youdao.com/jsonapi_s?doctype=json&jsonversion=4&q=ok");
            }
            catch { }
        });
    }

    public void ClearCaches()
    {
        _cache.Clear();
        _wordCache.Clear();
    }

    public static string DetectLanguage(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "en";
        int kana = 0, hangul = 0, cyrillic = 0, cjk = 0, french = 0, german = 0;
        foreach (char c in text)
        {
            if ((c >= 0x3040 && c <= 0x30FF)) kana++;
            else if ((c >= 0xAC00 && c <= 0xD7AF) || (c >= 0x1100 && c <= 0x11FF)) hangul++;
            else if (c >= 0x0400 && c <= 0x04FF) cyrillic++;
            else if ((c >= 0x4E00 && c <= 0x9FFF) || (c >= 0x3400 && c <= 0x4DBF)) cjk++;
            else if ("éèêëàâçùûôîïœ".IndexOf(char.ToLowerInvariant(c)) >= 0) french++;
            else if ("äöüß".IndexOf(char.ToLowerInvariant(c)) >= 0) german++;
        }
        if (kana >= 1) return "ja";
        if (hangul >= 1) return "ko";
        if (cyrillic >= 2) return "ru";
        if (cjk >= 2) return "zh";
        if (german >= 1) return "de";
        if (french >= 1) return "fr";
        return "en";
    }

    public static string LangDisplayName(string code) => code switch
    {
        "zh" => "简体中文",
        "en" => "英语",
        "ja" => "日语",
        "ko" => "韩语",
        "fr" => "法语",
        "de" => "德语",
        "ru" => "俄语",
        _ => "简体中文"
    };

    public async Task<TranslationResult> TranslateAsync(string text, long ocrMs = 0, string? sourceLang = null, string? targetLang = null)
    {
        var clean = (text ?? "").Trim();
        if (string.IsNullOrWhiteSpace(clean))
        {
            return new TranslationResult
            {
                OriginalText = "",
                TranslatedText = "（未识别到文字，请重新框选清晰区域）",
                OcrMs = ocrMs,
                TranslateMs = 0,
                EngineName = "本地"
            };
        }

        string src = string.IsNullOrWhiteSpace(sourceLang) ? _settings.Current.SourceLanguage : sourceLang;
        string tgt = string.IsNullOrWhiteSpace(targetLang) ? _settings.Current.TargetLanguage : targetLang;

        string detectedSrc = src == "auto" ? DetectLanguage(clean) : src;
        // Smart default: if source is auto-detected as Chinese and target is also Chinese, auto-translate to English!
        string effectiveTgt = (src == "auto" && detectedSrc == "zh" && tgt == "zh") ? "en" : tgt;

        var cacheKey = $"{_settings.Current.PreferredEngine}:{detectedSrc}->{effectiveTgt}:{clean}";
        if (_cache.TryGetValue(cacheKey, out var cached))
        {
            return new TranslationResult
            {
                OriginalText = cached.OriginalText,
                TranslatedText = cached.TranslatedText,
                EngineName = cached.EngineName + " (缓存)",
                OcrMs = ocrMs,
                TranslateMs = 0,
                Phonetic = cached.Phonetic,
                WordTag = cached.WordTag,
                SingleWordDetail = cached.SingleWordDetail,
                MatchedDictWords = _dict.ExtractMatchedWords(clean)
            };
        }

        var sw = Stopwatch.StartNew();
        bool isSingleEnglishWord = detectedSrc == "en" && effectiveTgt == "zh" && Regex.IsMatch(clean, @"^[A-Za-z][A-Za-z\-']{1,30}$");

        if (isSingleEnglishWord)
        {
            var rich = await LookupRichWordAsync(clean);
            sw.Stop();
            var res = new TranslationResult
            {
                OriginalText = clean,
                TranslatedText = string.IsNullOrWhiteSpace(rich.FlatTranslation) ? "（未查到释义）" : rich.FlatTranslation,
                Phonetic = !string.IsNullOrEmpty(rich.UsPhonetic) ? rich.UsPhonetic : rich.UkPhonetic,
                WordTag = string.Join("/", rich.Tags.Take(4)),
                EngineName = rich.SourceDicts.Count > 0 ? string.Join(" + ", rich.SourceDicts.Take(2)) : "通用词典",
                OcrMs = ocrMs,
                TranslateMs = sw.ElapsedMilliseconds,
                SingleWordDetail = rich,
                MatchedDictWords = _dict.ExtractMatchedWords(clean)
            };
            _cache[cacheKey] = res;
            return res;
        }

        TranslationResult result;
        if (_settings.Current.PreferredEngine == "OpenAI" && !string.IsNullOrWhiteSpace(_settings.Current.OpenAiApiKey))
        {
            result = await TranslateWithOpenAiAsync(clean, ocrMs, sw, effectiveTgt);
            if (!string.IsNullOrEmpty(result.ErrorMessage))
                result = await TranslateWithYoudaoAsync(clean, ocrMs, sw, detectedSrc, effectiveTgt);
        }
        else
        {
            result = await TranslateWithYoudaoAsync(clean, ocrMs, sw, detectedSrc, effectiveTgt);
        }

        result.MatchedDictWords = _dict.ExtractMatchedWords(clean);
        if (string.IsNullOrEmpty(result.ErrorMessage) && !string.IsNullOrWhiteSpace(result.TranslatedText))
        {
            if (_cache.Count > 300) _cache.Clear();
            _cache[cacheKey] = result;
        }
        return result;
    }

    /// <summary>
    /// Full dictionary lookup that ALWAYS preserves the universal general dictionary (Youdao full +
    /// web_trans + suggest fallback) and overlays all user-enabled/imported dictionaries (CET-4/CET-6/KaoYan/ECDICT).
    /// </summary>
    public async Task<RichWordDetail> LookupRichWordAsync(string rawWord)
    {
        var w = DictionaryService.CleanWord(rawWord);
        if (string.IsNullOrWhiteSpace(w))
            return new RichWordDetail { Word = rawWord };

        var cacheKey = w.ToLowerInvariant();
        if (_wordCache.TryGetValue(cacheKey, out var cached))
            return cached;

        var sw = Stopwatch.StartNew();
        var local = _dict.LookupRich(w);
        var detail = local ?? new RichWordDetail { Word = w };

        // Always enrich from the universal general dictionary unless local already has complete rich data
        bool needGeneralDict = local == null
            || detail.Meanings.Count == 0
            || detail.Phrases.Count == 0
            || detail.Sentences.Count == 0
            || string.IsNullOrWhiteSpace(detail.UsPhonetic);

        if (needGeneralDict)
        {
            // Prefer lowercase query for standard English words so capitalized UI words
            // (e.g. "Preferences", "Settings", "Enable") don't mis-match proper nouns!
            var lower = w.ToLowerInvariant();
            bool isAllCapsAcronym = w.Length >= 2 && w.Length <= 6 && w.All(char.IsUpper);
            string primaryQuery = isAllCapsAcronym ? w : lower;

            await FetchAndMergeYoudaoAsync(detail, primaryQuery);

            // If still no meanings and original casing differs (e.g., "GitHub", "Claude"), try original casing
            if (detail.Meanings.Count == 0 && primaryQuery != w)
            {
                await FetchAndMergeYoudaoAsync(detail, w);
            }

            // Fallback 2: Youdao Suggest API (covers inflections, compounds, tech terms)
            if (detail.Meanings.Count == 0)
            {
                await FetchYoudaoSuggestFallbackAsync(detail, lower);
            }

            // Fallback 3: Baidu sug API (fast domestic fallback)
            if (detail.Meanings.Count == 0)
            {
                await FetchBaiduSugFallbackAsync(detail, lower);
            }
        }

        sw.Stop();
        detail.LookupMs = sw.ElapsedMilliseconds;
        if (detail.Meanings.Count > 0)
        {
            detail.FlatTranslation = string.Join("\n", detail.Meanings.Select(m => string.IsNullOrEmpty(m.Pos) ? m.Meaning : $"{m.Pos} {m.Meaning}"));
        }

        if (detail.Meanings.Count > 0 || detail.Phrases.Count > 0)
        {
            if (_wordCache.Count > 600) _wordCache.Clear();
            _wordCache[cacheKey] = detail;
        }
        return detail;
    }

    private async Task FetchAndMergeYoudaoAsync(RichWordDetail detail, string query)
    {
        try
        {
            var url = $"https://dict.youdao.com/jsonapi_s?doctype=json&jsonversion=4&q={Uri.EscapeDataString(query)}";
            var json = await _http.GetStringAsync(url);
            MergeYoudaoRichJson(detail, json);
        }
        catch { }
    }

    private async Task FetchYoudaoSuggestFallbackAsync(RichWordDetail detail, string query)
    {
        try
        {
            var url = $"https://dict.youdao.com/suggest?num=3&ver=3.0&doctype=json&cache=false&le=en&q={Uri.EscapeDataString(query)}";
            var json = await _http.GetStringAsync(url);
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Object &&
                data.TryGetProperty("entries", out var entries) && entries.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in entries.EnumerateArray())
                {
                    var entryWord = SafeGetString(item, "entry");
                    var explain = SafeGetString(item, "explain");
                    if (!string.IsNullOrWhiteSpace(explain) &&
                        (entryWord.Equals(query, StringComparison.OrdinalIgnoreCase) || detail.Meanings.Count == 0))
                    {
                        detail.Meanings.Add(new MeaningItem { Pos = "", Meaning = explain });
                        if (!detail.SourceDicts.Contains("通用词典")) detail.SourceDicts.Add("通用词典");
                        break;
                    }
                }
            }
        }
        catch { }
    }

    private async Task FetchBaiduSugFallbackAsync(RichWordDetail detail, string query)
    {
        try
        {
            using var content = new FormUrlEncodedContent(new[] { new KeyValuePair<string, string>("kw", query) });
            var resp = await _http.PostAsync("https://fanyi.baidu.com/sug", content);
            if (!resp.IsSuccessStatusCode) return;
            var json = await resp.Content.ReadAsStringAsync();
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in data.EnumerateArray())
                {
                    var k = SafeGetString(item, "k");
                    var v = SafeGetString(item, "v");
                    if (!string.IsNullOrWhiteSpace(v) && (k.Equals(query, StringComparison.OrdinalIgnoreCase) || detail.Meanings.Count == 0))
                    {
                        detail.Meanings.Add(new MeaningItem { Pos = "", Meaning = v });
                        if (!detail.SourceDicts.Contains("通用词典")) detail.SourceDicts.Add("通用词典");
                        break;
                    }
                }
            }
        }
        catch { }
    }

    private static string SafeGetString(JsonElement elem, string propName)
    {
        if (elem.ValueKind != JsonValueKind.Object) return "";
        if (!elem.TryGetProperty(propName, out var val)) return "";
        return val.ValueKind == JsonValueKind.String ? (val.GetString()?.Trim() ?? "") : "";
    }

    private static void MergeYoudaoRichJson(RichWordDetail detail, string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object) return;

        var seenTags = new HashSet<string>(detail.Tags, StringComparer.OrdinalIgnoreCase);
        var seenMeanings = new HashSet<string>(detail.Meanings.Select(m => $"{m.Pos}:{m.Meaning}"), StringComparer.OrdinalIgnoreCase);
        var seenPhrases = new HashSet<string>(detail.Phrases.Select(p => p.Phrase), StringComparer.OrdinalIgnoreCase);
        var seenSents = new HashSet<string>(detail.Sentences.Select(s => s.English), StringComparer.OrdinalIgnoreCase);

        bool addedOnline = false;

        // 1. ec (phonetics, exam_type, meanings, word forms) — fully null/type safe!
        if (root.TryGetProperty("ec", out var ec) && ec.ValueKind == JsonValueKind.Object)
        {
            if (ec.TryGetProperty("exam_type", out var exams) && exams.ValueKind == JsonValueKind.Array)
            {
                foreach (var ex in exams.EnumerateArray())
                {
                    if (ex.ValueKind == JsonValueKind.String)
                    {
                        var s = ex.GetString()?.Trim();
                        if (!string.IsNullOrWhiteSpace(s) && seenTags.Add(s))
                            detail.Tags.Add(s);
                    }
                }
            }

            if (ec.TryGetProperty("word", out var wordElem))
            {
                var wordObjects = new List<JsonElement>();
                if (wordElem.ValueKind == JsonValueKind.Object) wordObjects.Add(wordElem);
                else if (wordElem.ValueKind == JsonValueKind.Array)
                    wordObjects.AddRange(wordElem.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.Object));

                foreach (var wordObj in wordObjects)
                {
                    var usp = SafeGetString(wordObj, "usphone");
                    var ukp = SafeGetString(wordObj, "ukphone");
                    if (string.IsNullOrWhiteSpace(detail.UsPhonetic) && !string.IsNullOrEmpty(usp))
                        detail.UsPhonetic = $"/{usp}/";
                    if (string.IsNullOrWhiteSpace(detail.UkPhonetic) && !string.IsNullOrEmpty(ukp))
                        detail.UkPhonetic = $"/{ukp}/";

                    if (wordObj.TryGetProperty("trs", out var trs) && trs.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var item in trs.EnumerateArray())
                        {
                            var pos = SafeGetString(item, "pos");
                            var tran = SafeGetString(item, "tran");
                            if (!string.IsNullOrWhiteSpace(tran) && seenMeanings.Add($"{pos}:{tran}"))
                            {
                                detail.Meanings.Add(new MeaningItem { Pos = pos, Meaning = tran });
                                addedOnline = true;
                            }
                            else if (string.IsNullOrWhiteSpace(tran) &&
                                     item.ValueKind == JsonValueKind.Object &&
                                     item.TryGetProperty("tr", out var legacyTrArr) &&
                                     legacyTrArr.ValueKind == JsonValueKind.Array)
                            {
                                foreach (var lt in legacyTrArr.EnumerateArray())
                                {
                                    if (lt.ValueKind == JsonValueKind.Object &&
                                        lt.TryGetProperty("l", out var lObj) && lObj.ValueKind == JsonValueKind.Object &&
                                        lObj.TryGetProperty("i", out var iArr) && iArr.ValueKind == JsonValueKind.Array)
                                    {
                                        foreach (var iv in iArr.EnumerateArray())
                                        {
                                            if (iv.ValueKind == JsonValueKind.String)
                                            {
                                                var s = iv.GetString()?.Trim();
                                                if (!string.IsNullOrWhiteSpace(s) && seenMeanings.Add($":{s}"))
                                                {
                                                    detail.Meanings.Add(new MeaningItem { Pos = "", Meaning = s });
                                                    addedOnline = true;
                                                }
                                            }
                                        }
                                    }
                                }
                            }
                        }
                    }

                    if (string.IsNullOrWhiteSpace(detail.WordForms) &&
                        wordObj.TryGetProperty("wfs", out var wfs) && wfs.ValueKind == JsonValueKind.Array)
                    {
                        var forms = new List<string>();
                        foreach (var wfWrap in wfs.EnumerateArray())
                        {
                            if (wfWrap.ValueKind == JsonValueKind.Object &&
                                wfWrap.TryGetProperty("wf", out var wf) && wf.ValueKind == JsonValueKind.Object)
                            {
                                var name = SafeGetString(wf, "name");
                                var val = SafeGetString(wf, "value");
                                if (!string.IsNullOrEmpty(name) && !string.IsNullOrEmpty(val))
                                    forms.Add($"{name}: {val}");
                            }
                        }
                        if (forms.Count > 0) detail.WordForms = string.Join(" · ", forms);
                    }
                }
            }
        }

        // 1b. simple phonetics fallback
        if ((string.IsNullOrWhiteSpace(detail.UsPhonetic) || string.IsNullOrWhiteSpace(detail.UkPhonetic)) &&
            root.TryGetProperty("simple", out var simple) && simple.ValueKind == JsonValueKind.Object &&
            simple.TryGetProperty("word", out var sWords) && sWords.ValueKind == JsonValueKind.Array)
        {
            foreach (var sw in sWords.EnumerateArray())
            {
                var usp = SafeGetString(sw, "usphone");
                var ukp = SafeGetString(sw, "ukphone");
                if (string.IsNullOrWhiteSpace(detail.UsPhonetic) && !string.IsNullOrEmpty(usp))
                    detail.UsPhonetic = $"/{usp}/";
                if (string.IsNullOrWhiteSpace(detail.UkPhonetic) && !string.IsNullOrEmpty(ukp))
                    detail.UkPhonetic = $"/{ukp}/";
            }
        }

        // 2. phrs (常用短语 / 搭配)
        if (root.TryGetProperty("phrs", out var phrsObj) && phrsObj.ValueKind == JsonValueKind.Object &&
            phrsObj.TryGetProperty("phrs", out var phrsArr) && phrsArr.ValueKind == JsonValueKind.Array)
        {
            foreach (var p in phrsArr.EnumerateArray().Take(6))
            {
                var hw = SafeGetString(p, "headword");
                var tr = SafeGetString(p, "translation");
                if (!string.IsNullOrEmpty(hw) && !string.IsNullOrEmpty(tr) && seenPhrases.Add(hw))
                {
                    detail.Phrases.Add(new PhraseItem { Phrase = hw, Translation = tr });
                    addedOnline = true;
                }
            }
        }

        // 3. blng_sents_part (双语例句)
        if (root.TryGetProperty("blng_sents_part", out var bsObj) && bsObj.ValueKind == JsonValueKind.Object &&
            bsObj.TryGetProperty("sentence-pair", out var spArr) && spArr.ValueKind == JsonValueKind.Array)
        {
            foreach (var sp in spArr.EnumerateArray().Take(3))
            {
                var en = SafeGetString(sp, "sentence");
                var cn = SafeGetString(sp, "sentence-translation");
                if (!string.IsNullOrEmpty(en) && seenSents.Add(en))
                {
                    detail.Sentences.Add(new ExampleSentence { English = en, Chinese = cn });
                    addedOnline = true;
                }
            }
        }

        // 4. syno (同近义词)
        if (string.IsNullOrWhiteSpace(detail.Synonyms) &&
            root.TryGetProperty("syno", out var syObj) && syObj.ValueKind == JsonValueKind.Object &&
            syObj.TryGetProperty("synos", out var syArr) && syArr.ValueKind == JsonValueKind.Array)
        {
            var words = new List<string>();
            foreach (var item in syArr.EnumerateArray().Take(3))
            {
                if (item.ValueKind == JsonValueKind.Object &&
                    item.TryGetProperty("ws", out var ws) && ws.ValueKind == JsonValueKind.Array)
                {
                    foreach (var w in ws.EnumerateArray())
                    {
                        if (w.ValueKind == JsonValueKind.String)
                        {
                            var s = w.GetString()?.Trim();
                            if (!string.IsNullOrWhiteSpace(s)) words.Add(s);
                        }
                    }
                }
            }
            if (words.Count > 0) detail.Synonyms = string.Join(", ", words.Distinct().Take(8));
        }

        // 5. web_trans fallback (covers tech terms, acronyms like OCR/API/MCP/GitHub/Sidebar, proper nouns!)
        if (detail.Meanings.Count == 0 &&
            root.TryGetProperty("web_trans", out var wtObj) && wtObj.ValueKind == JsonValueKind.Object &&
            wtObj.TryGetProperty("web-translation", out var wtArr) && wtArr.ValueKind == JsonValueKind.Array)
        {
            foreach (var entry in wtArr.EnumerateArray().Take(2))
            {
                if (entry.ValueKind == JsonValueKind.Object &&
                    entry.TryGetProperty("trans", out var tArr) && tArr.ValueKind == JsonValueKind.Array)
                {
                    var vals = tArr.EnumerateArray()
                        .Select(x => SafeGetString(x, "value"))
                        .Where(s => !string.IsNullOrEmpty(s))
                        .Take(4)
                        .ToList();
                    if (vals.Count > 0)
                    {
                        var joined = string.Join("；", vals);
                        if (seenMeanings.Add($"网络:{joined}"))
                        {
                            detail.Meanings.Add(new MeaningItem { Pos = "网络", Meaning = joined });
                            addedOnline = true;
                        }
                    }
                }
            }
        }

        // 6. Fallback fanyi.tran if still empty
        if (detail.Meanings.Count == 0 &&
            root.TryGetProperty("fanyi", out var fanyi) && fanyi.ValueKind == JsonValueKind.Object)
        {
            var ftran = SafeGetString(fanyi, "tran");
            if (!string.IsNullOrEmpty(ftran))
            {
                detail.Meanings.Add(new MeaningItem { Pos = "", Meaning = ftran });
                addedOnline = true;
            }
        }

        if (addedOnline && !detail.SourceDicts.Contains("通用词典"))
            detail.SourceDicts.Add("通用词典");
    }

    private async Task<string> CallYoudaoSingleHopAsync(string text, string le)
    {
        var normalized = text.Replace("\r\n", "\n").Trim();
        var url = $"https://dict.youdao.com/jsonapi_s?doctype=json&jsonversion=4&le={Uri.EscapeDataString(le)}&q={Uri.EscapeDataString(normalized)}";
        var json = await _http.GetStringAsync(url);

        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        if (root.TryGetProperty("fanyi", out var fanyi) && fanyi.ValueKind == JsonValueKind.Object)
        {
            var t = SafeGetString(fanyi, "tran");
            if (!string.IsNullOrWhiteSpace(t)) return t;
        }
        if (root.TryGetProperty("ec", out var ec) && ec.ValueKind == JsonValueKind.Object &&
            ec.TryGetProperty("word", out var wo) && wo.ValueKind == JsonValueKind.Object &&
            wo.TryGetProperty("trs", out var trs) && trs.ValueKind == JsonValueKind.Array)
        {
            var lines = trs.EnumerateArray()
                .Select(i => { var p = SafeGetString(i, "pos"); var tr = SafeGetString(i, "tran"); return string.IsNullOrEmpty(p) ? tr : $"{p} {tr}"; })
                .Where(s => !string.IsNullOrWhiteSpace(s)).ToList();
            if (lines.Count > 0) return string.Join("\n", lines);
        }
        if (root.TryGetProperty("ce", out var ce) && ce.ValueKind == JsonValueKind.Object &&
            ce.TryGetProperty("word", out var cw) && cw.ValueKind == JsonValueKind.Object &&
            cw.TryGetProperty("trs", out var ctrs) && ctrs.ValueKind == JsonValueKind.Array)
        {
            var lines = ctrs.EnumerateArray().Select(i => SafeGetString(i, "#text")).Where(s => !string.IsNullOrWhiteSpace(s)).ToList();
            if (lines.Count > 0) return string.Join("；", lines);
        }
        if (root.TryGetProperty("web_trans", out var wt) && wt.ValueKind == JsonValueKind.Object &&
            wt.TryGetProperty("web-translation", out var wtArr) && wtArr.ValueKind == JsonValueKind.Array)
        {
            var first = wtArr.EnumerateArray().FirstOrDefault();
            if (first.ValueKind == JsonValueKind.Object && first.TryGetProperty("trans", out var tArr) && tArr.ValueKind == JsonValueKind.Array)
            {
                var joined = string.Join("；", tArr.EnumerateArray().Select(x => SafeGetString(x, "value")).Where(s => !string.IsNullOrEmpty(s)).Take(3));
                if (!string.IsNullOrWhiteSpace(joined)) return joined;
            }
        }
        return "";
    }

    private async Task<TranslationResult> TranslateWithYoudaoAsync(string text, long ocrMs, Stopwatch sw, string srcLang, string tgtLang)
    {
        try
        {
            string translated;
            if (srcLang == tgtLang)
            {
                translated = text;
            }
            else if (tgtLang == "zh")
            {
                translated = await CallYoudaoSingleHopAsync(text, srcLang);
            }
            else if (srcLang == "zh")
            {
                translated = await CallYoudaoSingleHopAsync(text, tgtLang);
            }
            else
            {
                // Cross non-Chinese pair (e.g., ja -> en, fr -> ko) via Chinese pivot
                var midZh = await CallYoudaoSingleHopAsync(text, srcLang);
                translated = !string.IsNullOrWhiteSpace(midZh)
                    ? await CallYoudaoSingleHopAsync(midZh, tgtLang)
                    : await CallYoudaoSingleHopAsync(text, tgtLang);
            }

            sw.Stop();
            if (string.IsNullOrWhiteSpace(translated))
                translated = "（未获取到翻译结果，可尝试切换上方源语言/目标语言）";

            return new TranslationResult
            {
                OriginalText = text,
                TranslatedText = translated,
                EngineName = $"有道多语 ({LangDisplayName(srcLang)}→{LangDisplayName(tgtLang)})",
                OcrMs = ocrMs,
                TranslateMs = sw.ElapsedMilliseconds
            };
        }
        catch (Exception ex)
        {
            sw.Stop();
            return new TranslationResult
            {
                OriginalText = text,
                TranslatedText = $"翻译请求失败：{ex.Message}",
                EngineName = "有道多语",
                OcrMs = ocrMs,
                TranslateMs = sw.ElapsedMilliseconds,
                ErrorMessage = ex.Message
            };
        }
    }

    private async Task<TranslationResult> TranslateWithOpenAiAsync(string text, long ocrMs, Stopwatch sw, string targetLang)
    {
        try
        {
            var baseUrl = _settings.Current.OpenAiBaseUrl.TrimEnd('/');
            var req = new HttpRequestMessage(HttpMethod.Post, $"{baseUrl}/chat/completions");
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _settings.Current.OpenAiApiKey.Trim());

            var tgtName = LangDisplayName(targetLang);
            var payload = new
            {
                model = _settings.Current.OpenAiModel,
                temperature = 0.1,
                messages = new[]
                {
                    new { role = "system", content = $"你是极速多语言翻译助手。将输入文本准确自然地翻译为{tgtName}。严格保持原文分行结构，只输出译文，不要多余解释。" },
                    new { role = "user", content = text }
                }
            };
            req.Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");
            var resp = await _http.SendAsync(req);
            var body = await resp.Content.ReadAsStringAsync();
            sw.Stop();

            if (!resp.IsSuccessStatusCode)
                return new TranslationResult { OriginalText = text, ErrorMessage = $"HTTP {(int)resp.StatusCode}", OcrMs = ocrMs, TranslateMs = sw.ElapsedMilliseconds };

            using var doc = JsonDocument.Parse(body);
            var content = doc.RootElement.GetProperty("choices")[0].GetProperty("message").GetProperty("content").GetString()?.Trim() ?? "";
            return new TranslationResult
            {
                OriginalText = text,
                TranslatedText = content,
                EngineName = $"AI ({_settings.Current.OpenAiModel})",
                OcrMs = ocrMs,
                TranslateMs = sw.ElapsedMilliseconds
            };
        }
        catch (Exception ex)
        {
            sw.Stop();
            return new TranslationResult { OriginalText = text, ErrorMessage = ex.Message, OcrMs = ocrMs, TranslateMs = sw.ElapsedMilliseconds };
        }
    }
}

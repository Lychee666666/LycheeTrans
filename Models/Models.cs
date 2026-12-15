using System;
using System.Collections.Generic;

namespace SnapTrans.Models;

public class ToolbarShortcuts
{
    public string Rectangle { get; set; } = "1";
    public string Ellipse { get; set; } = "2";
    public string Arrow { get; set; } = "3";
    public string Brush { get; set; } = "4";
    public string Mosaic { get; set; } = "5";
    public string Text { get; set; } = "6";
    public string Highlight { get; set; } = "7";
    public string NumberStep { get; set; } = "8";
    public string ColorPicker { get; set; } = "9";
    public string ExtractText { get; set; } = "T";
    public string Translate { get; set; } = "F";
    public string Pin { get; set; } = "R";
    public string SaveAs { get; set; } = "S";
    public string CopyClipboard { get; set; } = "Enter";
}

public class AppSettings
{
    // Global hotkeys
    public string ScreenshotHotkey { get; set; } = "Win+Shift+S";
    public string ToolbarCaptureHotkey { get; set; } = "Win+Shift+D";
    public string SelectionHotkey { get; set; } = "Alt+Q";
    public string MainWindowHotkey { get; set; } = "Alt+W";

    // Capture & Popup behavior
    public bool AutoTranslateOnRelease { get; set; } = true;
    public bool KeepPopupOpenOnBlur { get; set; } = false; // Default false: auto-hide on blur; true: stays open until manually closed
    public double PopupWidth { get; set; } = 540;
    public double PopupHeight { get; set; } = 0; // 0 = auto height until user resizes
    public double PopupOrigRowStar { get; set; } = 1.0;
    public double PopupTransRowStar { get; set; } = 1.2;
    public double PopupDictRowStar { get; set; } = 1.1;
    public double PopupOpacity { get; set; } = 0.96; // Background opacity: 0.0 ~ 1.0 (0% ~ 100%)
    public double PopupTextOpacity { get; set; } = 1.0; // Text opacity: 0.0 ~ 1.0 (0% ~ 100%)
    public double PopupFontSize { get; set; } = 14.5; // Screenshot popup font size (10 ~ 28)
    public double ReaderFontSize { get; set; } = 14.0; // Literature reader right-panel font size (10 ~ 28)
    public string PopupBgColor { get; set; } = "";   // Empty = follow global theme; otherwise #RRGGBB
    public string PopupTextColor { get; set; } = ""; // Empty = follow global theme; otherwise #RRGGBB

    // Persistent Layout Memory for ALL MainWindow Panels & Splitters
    public double MainWindowWidth { get; set; } = 1160;
    public double MainWindowHeight { get; set; } = 740;
    public bool MainWindowMaximized { get; set; } = false;
    public double SidebarWidth { get; set; } = 228;
    public bool SidebarCollapsed { get; set; } = false;
    public double ReaderLeftColStar { get; set; } = 1.48;
    public double ReaderRightColStar { get; set; } = 1.0;
    public double ReaderOrigRowStar { get; set; } = 0.9;
    public double ReaderTransRowStar { get; set; } = 1.15;
    public double ReaderBottomRowStar { get; set; } = 0.65;
    public double LookupInputRowHeight { get; set; } = 150;
    public double DictTopRowHeight { get; set; } = 0; // 0 = Auto until user drags splitter
    public bool AutoCopyImageToClipboard { get; set; } = true;
    public bool AutoSaveLookedUpWords { get; set; } = false;
    public bool LaunchAtStartup { get; set; } = true;

    // Gallery & Save settings
    public bool AutoSaveScreenshots { get; set; } = true;
    public bool CopyAutoSave { get; set; } = true;
    public bool EnableManualSavePrompt { get; set; } = true;
    public string GalleryPath { get; set; } = "";
    public string RetentionPolicy { get; set; } = "permanent";
    public string SaveImageFormat { get; set; } = "PNG"; // PNG | JPG
    public bool ClipboardMonitorEnabled { get; set; } = false;

    // Screen Recording settings
    public bool RecordMicEnabled { get; set; } = true;
    public string RecordMicDevice { get; set; } = "";
    public string RecordSavePath { get; set; } = "";
    public bool RecordCountdownEnabled { get; set; } = true;

    // Built-in dictionary toggles (user chooses whether to enable)
    public List<string> EnabledBuiltinDicts { get; set; } = new();

    // Translation engine & default languages
    public string PreferredEngine { get; set; } = "Youdao";
    public string SourceLanguage { get; set; } = "auto"; // auto | en | zh | ja | ko | fr | de | ru
    public string TargetLanguage { get; set; } = "zh";   // zh | en | ja | ko | fr | de | ru
    public string OpenAiBaseUrl { get; set; } = "https://api.deepseek.com/v1";
    public string OpenAiApiKey { get; set; } = "";
    public string OpenAiModel { get; set; } = "deepseek-chat";

    // UI Theme, Free Custom Colors & Recent Literature History
    public string ThemeId { get; set; } = "dark"; // dark | light | eyecare | warmpaper | ocean | sakura
    public string CustomAccentColor { get; set; } = ""; // Empty = use preset default; otherwise #RRGGBB
    public string CustomTitleColor { get; set; } = "";  // Empty = use preset default; otherwise #RRGGBB
    public string CustomTextColor { get; set; } = "";   // Empty = use preset default; otherwise #RRGGBB
    public string CustomBgColor { get; set; } = "";     // Empty = use preset default; otherwise #RRGGBB
    public double GalleryCardWidth { get; set; } = 272; // User-resizable gallery card width (210..420)
    public List<RecentDocItem> RecentDocuments { get; set; } = new();

    public ToolbarShortcuts ToolbarKeys { get; set; } = new();
}

public class RecentDocItem
{
    public string FilePath { get; set; } = "";
    public string FileName { get; set; } = "";
    public long FileSizeBytes { get; set; }
    public int LastPageIndex { get; set; }
    public int PageCount { get; set; }
    public DateTime LastOpenedAt { get; set; } = DateTime.Now;
}

public class GalleryItem
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string FilePath { get; set; } = "";
    public string FileName { get; set; } = "";
    public int Width { get; set; }
    public int Height { get; set; }
    public string OcrPreview { get; set; } = "";
    public string TranslationPreview { get; set; } = "";
    public DateTime CreatedAt { get; set; } = DateTime.Now;
}

public class PhraseItem
{
    public string Phrase { get; set; } = "";
    public string Translation { get; set; } = "";
}

public class ExampleSentence
{
    public string English { get; set; } = "";
    public string Chinese { get; set; } = "";
}

public class MeaningItem
{
    public string Pos { get; set; } = "";
    public string Meaning { get; set; } = "";
}

public class DictEntry
{
    public string Word { get; set; } = "";
    public string Phonetic { get; set; } = "";
    public string UkPhonetic { get; set; } = "";
    public string UsPhonetic { get; set; } = "";
    public string Translation { get; set; } = "";
    public string Tag { get; set; } = "";
    public string DictName { get; set; } = "";
    public string WordForms { get; set; } = "";
    public string Synonyms { get; set; } = "";
    public List<PhraseItem> Phrases { get; set; } = new();
    public List<ExampleSentence> Sentences { get; set; } = new();
}

public class RichWordDetail
{
    public string Word { get; set; } = "";
    public string UkPhonetic { get; set; } = "";
    public string UsPhonetic { get; set; } = "";
    public List<string> Tags { get; set; } = new();
    public List<string> SourceDicts { get; set; } = new();
    public List<MeaningItem> Meanings { get; set; } = new();
    public List<PhraseItem> Phrases { get; set; } = new();
    public List<ExampleSentence> Sentences { get; set; } = new();
    public string WordForms { get; set; } = "";
    public string Synonyms { get; set; } = "";
    public string FlatTranslation { get; set; } = "";
    public long LookupMs { get; set; }
}

public class DictMetadata
{
    public string Name { get; set; } = "";
    public string FileName { get; set; } = "";
    public string DefaultTag { get; set; } = "";
    public int WordCount { get; set; }
    public bool IsBuiltin { get; set; }
    public string BuiltinId { get; set; } = "";
    public DateTime ImportedAt { get; set; } = DateTime.Now;
}

public class BuiltinDictInfo
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Tag { get; set; } = "";
    public string GzFileName { get; set; } = "";
    public string Description { get; set; } = "";
}

public class VocabItem
{
    public string Word { get; set; } = "";
    public string Phonetic { get; set; } = "";
    public string Translation { get; set; } = "";
    public string PhrasesSummary { get; set; } = "";
    public string Context { get; set; } = "";
    public string Tag { get; set; } = "";
    public int QueryCount { get; set; } = 1;
    public bool Mastered { get; set; } = false;
    public DateTime AddedAt { get; set; } = DateTime.Now;
    public DateTime LastSeenAt { get; set; } = DateTime.Now;
}

public enum HotkeyState
{
    Registered,
    Disabled,
    Conflict,
    Duplicate,
    InvalidFormat
}

public class HotkeySlotResult
{
    public string SlotKey { get; set; } = "";
    public string Label { get; set; } = "";
    public string Hotkey { get; set; } = "";
    public HotkeyState State { get; set; }
    public int Win32Error { get; set; }
    public string Message { get; set; } = "";
}

public class HotkeyRegistrationReport
{
    public HotkeySlotResult Screenshot { get; set; } = new();
    public HotkeySlotResult ToolbarCapture { get; set; } = new();
    public HotkeySlotResult Selection { get; set; } = new();
    public HotkeySlotResult MainWindow { get; set; } = new();
    public string Summary { get; set; } = "";
    public bool AllSucceeded =>
        Screenshot.State is HotkeyState.Registered or HotkeyState.Disabled &&
        ToolbarCapture.State is HotkeyState.Registered or HotkeyState.Disabled &&
        Selection.State is HotkeyState.Registered or HotkeyState.Disabled &&
        MainWindow.State is HotkeyState.Registered or HotkeyState.Disabled;
}

public class TranslationResult
{
    public string OriginalText { get; set; } = "";
    public string TranslatedText { get; set; } = "";
    public string EngineName { get; set; } = "";
    public long OcrMs { get; set; }
    public long TranslateMs { get; set; }
    public string Phonetic { get; set; } = "";
    public string WordTag { get; set; } = "";
    public List<DictEntry> MatchedDictWords { get; set; } = new();
    public RichWordDetail? SingleWordDetail { get; set; }
    public string? ErrorMessage { get; set; }
}

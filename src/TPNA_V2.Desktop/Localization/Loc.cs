using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using TPNA_V2.Desktop.Mvvm;

namespace TPNA_V2.Desktop.Localization;

/// <summary>
/// Lightweight live localization service for the Desktop UI (English / Turkish).
/// Views bind to <c>{Binding [Key], Source={x:Static loc:Loc.Current}}</c>, so flipping
/// <see cref="Language"/> updates every bound control immediately without restarting the window.
/// </summary>
public sealed class Loc : ObservableObject
{
    public const string English = "en";
    public const string Turkish = "tr";

    private static readonly IReadOnlyDictionary<string, string> En = new ReadOnlyDictionary<string, string>(
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            // Navigation rail & app chrome
            ["App.Subtitle"] = "profile nesting",
            ["Nav.Setup"] = "Setup",
            ["Nav.Results"] = "Results",
            ["Nav.Preview"] = "3D preview",
            ["Nav.Export"] = "Export",
            ["Nav.LangToggle"] = "EN / TR",
            ["Nav.LangToggleTooltip"] = "Switch UI language between English and Turkish",

            // Setup screen
            ["Setup.Title"] = "Job setup",
            ["Setup.Subtitle"] = "Import CAD parts and set quantities, then configure the stock rack they are cut from.",
            ["Setup.OpenJob"] = "Open job…",
            ["Setup.SaveJob"] = "Save job…",
            ["Setup.Parts"] = "Parts",
            ["Setup.ImportParts"] = "Import parts…",
            ["Setup.OutputFolder"] = "Output folder",
            ["Setup.Browse"] = "Browse…",
            ["Setup.RemnantMin"] = "Remnant minimum (mm)",
            ["Setup.InterPartGap"] = "Inter-part gap (mm)",
            ["Setup.Kerf"] = "Kerf (mm)",
            ["Setup.StartGap"] = "Start gap (mm)",
            ["Setup.HeadTrim"] = "Head trim (mm)",
            ["Setup.HeadTrimTooltip"] = "Optional squaring cut removed from the raw stock start (consumes head trim + kerf when > 0).",
            ["Setup.RightClamp"] = "Right clamp deadzone (mm)",
            ["Setup.ClampTailRecovery"] = "Clamp tail recovery",
            ["Setup.ClampTailRecoveryCheck"] = "Reclaim right clamp deadzone with a clean 90° tail piece flush at stock end",
            ["Setup.ClampTailRecoveryTooltip"] = "Places an eligible part (clean 90° rear end, no holes or cuts inside the clamp zone) flush at the raw stock end. The tail piece stays GOOD in the chuck (rear end raw) and any space ahead of it drops as isolated scrap or remnant.",
            ["Setup.Strategy"] = "Strategy",
            ["Setup.Objective"] = "Objective",
            ["Setup.CommonCuts"] = "Common cuts",
            ["Setup.CommonCutsCheck"] = "Allow valid mating cuts to share one cut",
            ["Setup.StockRack"] = "Stock rack",
            ["Setup.StockRackHint"] = "Categorize every bar in stock by profile family, dimensions, material, length, and count (e.g. 4 × 40x40x2 S235, 1 × 40x40x3 S235, 5 × 40x60x2 304 Stainless).",
            ["Setup.EmptyStockRack"] = "No profile bars listed yet — click '+ Add stock profile' or 'Populate from imported parts'.",
            ["Setup.DefaultMaterial"] = "Fallback stock material",
            ["Setup.Unlimited"] = "Unlimited",
            ["Setup.Remove"] = "Remove",
            ["Setup.AddStockLength"] = "Add fallback length",
            ["Setup.FallbackRack"] = "Fallback bars",
            ["Setup.FallbackRackCheck"] = "Use fallback bars for profiles not listed in the stock rack",
            ["Setup.PullIntoRack"] = "Pull into rack",
            ["Setup.Clear"] = "Clear",
            ["Setup.ProfileOverrides"] = "Categorized stock inventory",
            ["Setup.ProfileOverridesHint"] = "Assign specific bar lengths, counts, and materials per profile.",
            ["Setup.AddProfileOverride"] = "+ Add stock profile",
            ["Setup.PopulateFromImported"] = "Populate from imported parts",
            ["Setup.ColCategory"] = "Category",
            ["Setup.CategoryIBeam"] = "I / H Beam (IPE / HEA / HEB)",
            ["Setup.ColDimensions"] = "Dimensions (mm)",
            ["Setup.ColMaterial"] = "Material",
            ["Setup.ColLength"] = "Length (mm)",
            ["Setup.ColCount"] = "Count",
            ["Setup.Preview3D"] = "3D preview",
            ["Setup.PreviewMeshCheck"] = "Write the display mesh this export's 3D preview draws",
            ["Setup.NestAndExport"] = "Nest & export",
            ["Setup.RunJob"] = "Run job",
            ["Setup.RecentJobs"] = "Recent jobs",
            ["Setup.Load"] = "Load",

            // Results screen
            ["Results.Title"] = "Results",
            ["Results.ReturnRemnants"] = "Return remnants to rack",
            ["Results.OpenHtmlReport"] = "Open HTML report",
            ["Results.PrintLabels"] = "Print labels",
            ["Results.ExportCsv"] = "Export CSV",
            ["Results.LegendPart"] = "part",
            ["Results.LegendWaste"] = "waste",
            ["Results.LegendSharedCut"] = "shared cut",
            ["Results.LegendStartGap"] = "start gap",
            ["Results.LegendHeadTrim"] = "head trim",
            ["Results.LegendRightClamp"] = "right clamp",
            ["Results.LegendRemnant"] = "reusable remnant",
            ["Results.LegendTailPiece"] = "tail piece (good in chuck)",
            ["Results.LegendIntermediateScrap"] = "isolated intermediate scrap",
            ["Results.LegendClampBoundary"] = "clamp boundary",
            ["Results.CutAngles"] = "Cut angles",
            ["Results.StrategyComparison"] = "Strategy comparison",
            ["Results.MaterialSummary"] = "Material & Purchasing Summary",
            ["Results.Material"] = "Material",
            ["Results.Density"] = "Density (kg/m³)",
            ["Results.Pricing"] = "Pricing",
            ["Results.UnitPrice"] = "Unit price",
            ["Results.Currency"] = "Currency",
            ["Results.Purchased"] = "Purchased",
            ["Results.NetParts"] = "Net parts",
            ["Results.Remnants"] = "Remnants",
            ["Results.Scrap"] = "Scrap",
            ["Results.EstTotalCost"] = "Est. total cost",
            ["Results.ScrapCost"] = "Scrap cost",
            ["Results.ColProfile"] = "Profile",
            ["Results.ColMaterial"] = "Material",
            ["Results.ColBarLength"] = "Bar Length",
            ["Results.ColBars"] = "Bars",
            ["Results.ColTotalM"] = "Total m",
            ["Results.ColWeightKg"] = "Weight kg",
            ["Results.ColEstCost"] = "Est. Cost",
            ["Results.InspectIn3D"] = "Inspect in 3D",
            ["Results.NeedsAttention"] = "Needs attention",

            // 3D preview screen
            ["Preview.Title"] = "3D preview",
            ["Preview.ControlsHint"] = "Drag to orbit · right/middle-drag to pan · wheel to zoom",
            ["Preview.Generate"] = "Generate 3D preview",
            ["Preview.Generating"] = "Generating 3D mesh…",
            ["Preview.Stock"] = "Stock",
            ["Preview.WholeBar"] = "Whole bar",
            ["Preview.ZoomToParts"] = "Zoom to parts",
            ["Preview.Reload"] = "Reload",
            ["Preview.Regenerate"] = "Regenerate",
            ["Preview.PrevPart"] = "Prev part",
            ["Preview.NextPart"] = "Next part",
            ["Preview.ColorByPart"] = "Color by part",
            ["Preview.PlacedParts"] = "Placed parts",
            ["Preview.Parts"] = "Parts",
            ["Preview.TailNoticeTitle"] = "Clamp tail recovery active",

            // Export screen
            ["Export.Title"] = "Export",
            ["Export.Subtitle"] = "Write one STEP file per stock from the plan.json in the folder below.",
            ["Export.OutputFolder"] = "Output folder",
            ["Export.OpenFolder"] = "Open folder",
            ["Export.CamFrame"] = "CAM frame / axis",
            ["Export.StocksToExport"] = "Stocks to export",
            ["Export.SelectAll"] = "Select all",
            ["Export.SelectNone"] = "Select none",
            ["Export.ExportStepFiles"] = "Export STEP files",
            ["Export.Exporting"] = "Exporting…",

            // Import Parts dialog
            ["Import.Title"] = "Parts to nest",
            ["Import.AddFolder"] = "Add folder…",
            ["Import.ImportBom"] = "Import BOM…",
            ["Import.SplitAssembly"] = "Split assembly…",
            ["Import.QuickHint"] = "Click quantity to edit · 0 skips · drop files or folders",
            ["Import.SearchParts"] = "Search parts…",
            ["Import.ResetView"] = "Reset view",
            ["Import.AssembliesTimes"] = "Assemblies ×",
            ["Import.Cancel"] = "Cancel",
            ["Import.Ok"] = "OK",
        });

    private static readonly IReadOnlyDictionary<string, string> Tr = new ReadOnlyDictionary<string, string>(
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            // Navigation rail & app chrome
            ["App.Subtitle"] = "profil yerleştirme",
            ["Nav.Setup"] = "Kurulum",
            ["Nav.Results"] = "Sonuçlar",
            ["Nav.Preview"] = "3B Önizleme",
            ["Nav.Export"] = "Dışa Aktar",
            ["Nav.LangToggle"] = "TR / EN",
            ["Nav.LangToggleTooltip"] = "Arayüz dilini İngilizce ve Türkçe arasında değiştir",

            // Setup screen
            ["Setup.Title"] = "İş Kurulumu",
            ["Setup.Subtitle"] = "CAD parçalarını içe aktarıp adetleri belirleyin, ardından kesim yapılacak stok rafını yapılandırın.",
            ["Setup.OpenJob"] = "İş Aç…",
            ["Setup.SaveJob"] = "İşi Kaydet…",
            ["Setup.Parts"] = "Parçalar",
            ["Setup.ImportParts"] = "Parçaları İçe Aktar…",
            ["Setup.OutputFolder"] = "Çıktı Klasörü",
            ["Setup.Browse"] = "Gözat…",
            ["Setup.RemnantMin"] = "Minimum artık boyu (mm)",
            ["Setup.InterPartGap"] = "Parçalar arası boşluk (mm)",
            ["Setup.Kerf"] = "Kesim payı / Kerf (mm)",
            ["Setup.StartGap"] = "Başlangıç payı (mm)",
            ["Setup.HeadTrim"] = "Baş kesim (mm)",
            ["Setup.HeadTrimTooltip"] = "Stok başındaki ham ucu düzeltme/temizleme kesimi (> 0 olduğunda baş kesim + kerf harcar).",
            ["Setup.RightClamp"] = "Sağ mengene ölü bölgesi (mm)",
            ["Setup.ClampTailRecovery"] = "Klemp payı geri kazanımı",
            ["Setup.ClampTailRecoveryCheck"] = "Temiz 90° kuyruk parçasını profil sonuna yaslayarak sağ mengene payını geri kazan",
            ["Setup.ClampTailRecoveryTooltip"] = "Uygun bir parçayı (arka ucu 90° düz kesim ve klemp bölgesinde delik/kesim yok) ham stok sonuna sıfır yaslar. Kuyruk parçası aynada SAĞLAM ürün olarak kalır (arka uç ham bırakılır); önünde boşluk kalırsa izole ara fire veya artık olarak düşer.",
            ["Setup.Strategy"] = "Strateji",
            ["Setup.Objective"] = "Optimizasyon hedefi",
            ["Setup.CommonCuts"] = "Ortak Kesimler",
            ["Setup.CommonCutsCheck"] = "Uygun birleşen uçların tek kesimi paylaşmasına izin ver",
            ["Setup.StockRack"] = "Stok Rafı",
            ["Setup.StockRackHint"] = "Stoktaki her boyu profil kategorisi, ölçü, malzeme, boy ve adede göre tanımlayın (örn. 4 × 40x40x2 S235, 1 × 40x40x3 S235, 5 × 40x60x2 304 Paslanmaz).",
            ["Setup.EmptyStockRack"] = "Henüz profil stoğu eklenmedi — '+ Stok profili ekle' veya 'İçe aktarılan parçalardan doldur' butonuna tıklayın.",
            ["Setup.DefaultMaterial"] = "Yedek stok malzemesi",
            ["Setup.Unlimited"] = "Sınırsız",
            ["Setup.Remove"] = "Kaldır",
            ["Setup.AddStockLength"] = "Yedek boy ekle",
            ["Setup.FallbackRack"] = "Yedek Stok Boyları",
            ["Setup.FallbackRackCheck"] = "Stok rafında listelenmeyen profiller için yedek boyları kullan",
            ["Setup.PullIntoRack"] = "Rafa ekle",
            ["Setup.Clear"] = "Temizle",
            ["Setup.ProfileOverrides"] = "Kategorili stok envanteri",
            ["Setup.ProfileOverridesHint"] = "Her kesit profili için stok boyu, adet ve malzeme tanımlayın.",
            ["Setup.AddProfileOverride"] = "+ Stok profili ekle",
            ["Setup.PopulateFromImported"] = "İçe aktarılan parçalardan doldur",
            ["Setup.ColCategory"] = "Kategori",
            ["Setup.CategoryIBeam"] = "I / H Profil (IPE / HEA / HEB)",
            ["Setup.ColDimensions"] = "Ölçüler (mm)",
            ["Setup.ColMaterial"] = "Malzeme",
            ["Setup.ColLength"] = "Boy (mm)",
            ["Setup.ColCount"] = "Adet",
            ["Setup.Preview3D"] = "3B Önizleme",
            ["Setup.PreviewMeshCheck"] = "Dışa aktarımda 3B önizleme için görüntü ağı oluştur",
            ["Setup.NestAndExport"] = "Yerleştir ve Dışa Aktar",
            ["Setup.RunJob"] = "İşi Çalıştır",
            ["Setup.RecentJobs"] = "Son İşler",
            ["Setup.Load"] = "Yükle",

            // Results screen
            ["Results.Title"] = "Sonuçlar",
            ["Results.ReturnRemnants"] = "Artıkları Rafa Geri Koy",
            ["Results.OpenHtmlReport"] = "HTML Raporu Aç",
            ["Results.PrintLabels"] = "Etiket Yazdır",
            ["Results.ExportCsv"] = "CSV Dışa Aktar",
            ["Results.LegendPart"] = "parça",
            ["Results.LegendWaste"] = "fire",
            ["Results.LegendSharedCut"] = "ortak kesim",
            ["Results.LegendStartGap"] = "başlangıç payı",
            ["Results.LegendHeadTrim"] = "baş kesim",
            ["Results.LegendRightClamp"] = "sağ mengene",
            ["Results.LegendRemnant"] = "kullanılabilir artık",
            ["Results.LegendTailPiece"] = "kuyruk parçası (aynada sağlam)",
            ["Results.LegendIntermediateScrap"] = "izole ara fire (düşen)",
            ["Results.LegendClampBoundary"] = "klemp sınırı",
            ["Results.CutAngles"] = "Kesim Açıları",
            ["Results.StrategyComparison"] = "Strateji Karşılaştırması",
            ["Results.MaterialSummary"] = "Malzeme ve Satın Alma Özeti",
            ["Results.Material"] = "Malzeme",
            ["Results.Density"] = "Yoğunluk (kg/m³)",
            ["Results.Pricing"] = "Fiyatlandırma",
            ["Results.UnitPrice"] = "Birim fiyat",
            ["Results.Currency"] = "Para birimi",
            ["Results.Purchased"] = "Satın alınan",
            ["Results.NetParts"] = "Net parçalar",
            ["Results.Remnants"] = "Artıklar",
            ["Results.Scrap"] = "Fire / Hurda",
            ["Results.EstTotalCost"] = "Tahm. toplam maliyet",
            ["Results.ScrapCost"] = "Fire maliyeti",
            ["Results.ColProfile"] = "Profil",
            ["Results.ColMaterial"] = "Malzeme",
            ["Results.ColBarLength"] = "Boy",
            ["Results.ColBars"] = "Adet",
            ["Results.ColTotalM"] = "Toplam m",
            ["Results.ColWeightKg"] = "Ağırlık kg",
            ["Results.ColEstCost"] = "Tahm. Maliyet",
            ["Results.InspectIn3D"] = "3B İncele",
            ["Results.NeedsAttention"] = "Dikkat Gerektirenler",

            // 3D preview screen
            ["Preview.Title"] = "3B Önizleme",
            ["Preview.ControlsHint"] = "Döndürmek için sürükleyin · kaydırmak için sağ/orta tuş · yakınlaştırmak için tekerlek",
            ["Preview.Generate"] = "3B Önizleme Oluştur",
            ["Preview.Generating"] = "3B ağ oluşturuluyor…",
            ["Preview.Stock"] = "Stok",
            ["Preview.WholeBar"] = "Tüm Boy",
            ["Preview.ZoomToParts"] = "Parçalara Odaklan",
            ["Preview.Reload"] = "Yenile",
            ["Preview.Regenerate"] = "Yeniden Oluştur",
            ["Preview.PrevPart"] = "Önceki Parça",
            ["Preview.NextPart"] = "Sonraki Parça",
            ["Preview.ColorByPart"] = "Parçaya göre renklendir",
            ["Preview.PlacedParts"] = "Yerleştirilen Parçalar",
            ["Preview.Parts"] = "Parçalar",
            ["Preview.TailNoticeTitle"] = "Klemp payı geri kazanımı aktif",

            // Export screen
            ["Export.Title"] = "Dışa Aktar",
            ["Export.Subtitle"] = "Aşağıdaki klasördeki plan.json dosyasından her stok boyu için bir STEP dosyası oluşturur.",
            ["Export.OutputFolder"] = "Çıktı Klasörü",
            ["Export.OpenFolder"] = "Klasörü Aç",
            ["Export.CamFrame"] = "CAM koordinat sistemi / eksen",
            ["Export.StocksToExport"] = "Dışa aktarılacak stoklar",
            ["Export.SelectAll"] = "Tümünü Seç",
            ["Export.SelectNone"] = "Seçimi Temizle",
            ["Export.ExportStepFiles"] = "STEP Dosyalarını Dışa Aktar",
            ["Export.Exporting"] = "Dışa aktarılıyor…",

            // Import Parts dialog
            ["Import.Title"] = "Yerleştirilecek Parçalar",
            ["Import.AddFolder"] = "Klasör Ekle…",
            ["Import.ImportBom"] = "BOM İçe Aktar…",
            ["Import.SplitAssembly"] = "Montaj Böl…",
            ["Import.QuickHint"] = "Adet düzenlemek için tıklayın · 0 atlar · dosya veya klasör sürükleyin",
            ["Import.SearchParts"] = "Parça ara…",
            ["Import.ResetView"] = "Görünümü Sıfırla",
            ["Import.AssembliesTimes"] = "Montaj ×",
            ["Import.Cancel"] = "İptal",
            ["Import.Ok"] = "Tamam",
        });

    private string _language = English;

    private Loc()
    {
    }

    public static Loc Current { get; } = new();

    public static Loc Instance => Current;

    public IEnumerable<string> AllKeys => En.Keys;

    public string Language
    {
        get => _language;
        set
        {
            string normalized = Normalize(value);
            if (SetProperty(ref _language, normalized))
            {
                OnPropertyChanged("Item[]");
            }
        }
    }

    public string this[string key] => Get(key, _language);

    public string Get(string key, string language)
    {
        if (string.IsNullOrEmpty(key))
        {
            return string.Empty;
        }

        IReadOnlyDictionary<string, string> table = string.Equals(Normalize(language), Turkish, StringComparison.Ordinal)
            ? Tr
            : En;

        if (table.TryGetValue(key, out string? value))
        {
            return value;
        }

        return En.TryGetValue(key, out string? fallback) ? fallback : key;
    }

    public bool TryGet(string key, string language, out string value)
    {
        IReadOnlyDictionary<string, string> table = string.Equals(Normalize(language), Turkish, StringComparison.Ordinal)
            ? Tr
            : En;
        return table.TryGetValue(key, out value!);
    }

    public string Toggle()
    {
        string next = _language == English ? Turkish : English;
        Language = next;
        return next;
    }

    public static string Normalize(string? language) =>
        string.Equals(language?.Trim(), Turkish, StringComparison.OrdinalIgnoreCase)
            ? Turkish
            : English;
}

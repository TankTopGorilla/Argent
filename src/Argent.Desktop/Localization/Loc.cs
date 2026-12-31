using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using Argent.Desktop.Mvvm;

namespace Argent.Desktop.Localization;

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
            ["Nav.About"] = "About",
            ["Nav.AboutTooltip"] = "About Argent, developer contact, and license notices",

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
            ["Setup.RemnantMinTooltip"] = "Leftovers at least this long go back on the rack instead of the scrap bin.",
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
            ["Setup.AddProfileOverride"] = "+ Add stock profile",
            ["Setup.PopulateFromImported"] = "Populate from imported parts",
            ["Setup.ColCategory"] = "Category",
            ["Setup.CategoryRectTube"] = "Rect / Square Tube",
            ["Setup.CategoryRoundPipe"] = "Round Pipe",
            ["Setup.CategoryChannel"] = "C-Channel (UNP)",
            ["Setup.CategoryAngle"] = "L-Angle",
            ["Setup.CategoryIBeam"] = "I / H Beam (IPE / HEA / HEB)",
            ["Setup.ObjectiveMinStocks"] = "Minimize bars used",
            ["Setup.ObjectiveMaxRemnant"] = "Maximize single longest remnant",
            ["Setup.ColDimensions"] = "Dimensions (mm)",
            ["Setup.ColMaterial"] = "Material",
            ["Setup.ColLength"] = "Length (mm)",
            ["Setup.ColCount"] = "Count",
            ["Setup.Preview3D"] = "3D preview",
            ["Setup.PreviewMeshCheck"] = "Write the display mesh this export's 3D preview draws",
            ["Setup.NestAndExport"] = "Nest & export",
            ["Setup.NestAndExportTooltip"] = "Run nesting and immediately export STEP files",
            ["Setup.RunJob"] = "Run job",
            ["Setup.RecentJobs"] = "Recent jobs",
            ["Setup.Load"] = "Load",

            // Run screen
            ["Run.Title"] = "Running job",
            ["Run.StockSuffix"] = " mm stock · ",
            ["Run.KerfPrefix"] = " · kerf ",
            ["Run.Cancel"] = "Cancel",
            ["Run.BackToSetup"] = "Back to setup",
            ["Run.FailedTitle"] = "The run failed",
            ["Run.CancelledNotice"] = "The run was cancelled; the recognition worker tree was stopped.",

            // StockBar tooltips
            ["StockBar.StartGap"] = "Start gap",
            ["StockBar.HeadTrim"] = "Head trim (+ kerf)",
            ["StockBar.RightClamp"] = "Right clamp deadzone",
            ["StockBar.InterlockTooltip"] = "INTERLOCK (separate cuts) · overlaps previous by {0} mm",
            ["StockBar.TailPieceTooltip"] = "TAIL · KEEP IN CHUCK (raw 90° rear end)",

            // Results screen
            ["Results.Title"] = "Results",
            ["Results.ReturnRemnants"] = "Return remnants to rack",
            ["Results.OpenHtmlReport"] = "Open HTML report",
            ["Results.PrintLabels"] = "Print labels",
            ["Results.ExportCsv"] = "Export CSV",
            ["Results.LegendPart"] = "part",
            ["Results.LegendWaste"] = "waste",
            ["Results.LegendSharedCut"] = "shared cut",
            ["Results.LegendInterlock"] = "interlocked tuck",
            ["Results.LegendStartGap"] = "start gap",
            ["Results.LegendHeadTrim"] = "head trim",
            ["Results.LegendRightClamp"] = "right clamp",
            ["Results.LegendRemnant"] = "reusable remnant",
            ["Results.LegendTailPiece"] = "tail piece (good in chuck)",
            ["Results.LegendIntermediateScrap"] = "isolated intermediate scrap",
            ["Results.LegendClampBoundary"] = "clamp boundary",
            ["Results.CutAngles"] = "Cut angles",
            ["Results.AngleNormal"] = "Normal-vs-axis (0° = square)",
            ["Results.AngleSaw"] = "Saw setting (90° = square)",
            ["Results.AngleBoth"] = "Both (normal + saw)",
            ["Results.PricingPerKg"] = "Per kg",
            ["Results.PricingPerMeter"] = "Per meter",
            ["Results.StrategyComparison"] = "Strategy comparison",
            ["Results.ColStrategy"] = "Strategy",
            ["Results.ColStocks"] = "Stocks",
            ["Results.ColUtilization"] = "Utilization",
            ["Results.ColLongestRemnant"] = "Longest remnant",
            ["Results.ColStatus"] = "Status",
            ["Results.StatusSelected"] = "Selected",
            ["Results.ColInstance"] = "Instance",
            ["Results.ColLength"] = "Length",
            ["Results.ColLeftCut"] = "Left cut",
            ["Results.ColRightCut"] = "Right cut",
            ["Results.ColStart"] = "Start",
            ["Results.ColEnd"] = "End",
            ["Results.ColSharedCut"] = "Shared cut",
            ["Results.ColOrientation"] = "Orientation",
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
            ["Preview.UnavailableHint"] = "Generate a 3D preview now, or export with \"3D preview\" on and press Reload.",
            ["Preview.Generate"] = "Generate 3D preview",
            ["Preview.Generating"] = "Generating 3D mesh…",
            ["Preview.Stock"] = "Stock",
            ["Preview.WholeBar"] = "Whole bar",
            ["Preview.WholeBarTooltip"] = "Frame the whole bar, remnant included.",
            ["Preview.ZoomToParts"] = "Zoom to parts",
            ["Preview.ZoomToPartsTooltip"] = "Frame the first part, where a cope or a bore is actually legible.",
            ["Preview.Reload"] = "Reload",
            ["Preview.ReloadTooltip"] = "Reload preview.json from the export folder.",
            ["Preview.Regenerate"] = "Regenerate",
            ["Preview.RegenerateTooltip"] = "Regenerate the 3D preview mesh from the current nesting plan.",
            ["Preview.PrevPart"] = "Prev part",
            ["Preview.PrevPartTooltip"] = "Focus the previous placed part on this bar.",
            ["Preview.NextPart"] = "Next part",
            ["Preview.NextPartTooltip"] = "Focus the next placed part on this bar.",
            ["Preview.ColorByPart"] = "Color by part",
            ["Preview.PlacedParts"] = "Placed parts",
            ["Preview.Parts"] = "Parts",
            ["Preview.TailNoticeTitle"] = "Clamp tail recovery active",

            // Export screen
            ["Export.Title"] = "Export",
            ["Export.Subtitle"] = "Write STEP and/or Laser G-Code files per stock from the plan.json in the folder below.",
            ["Export.OutputFolder"] = "Output folder",
            ["Export.OpenFolder"] = "Open folder",
            ["Export.Format"] = "Export format",
            ["Export.FormatStep"] = "STEP (.step)",
            ["Export.FormatGCode"] = "Laser G-Code (.nc + toolpath.json)",
            ["Export.FormatBoth"] = "STEP + Laser G-Code",
            ["Export.CamFrame"] = "CAM frame / axis",
            ["Export.LaserSettings"] = "Laser G-Code settings",
            ["Export.LaserSettingsHint"] = "Configure tube laser kinematics, post-processor dialect, and cutting parameters for .nc output.",
            ["Export.PostProcessor"] = "Post-processor",
            ["Export.PostGenericIso"] = "Generic ISO / Fanuc (.nc)",
            ["Export.PostBochuFscut"] = "Bochu FSCUT / TubePro",
            ["Export.PostSiemens840D"] = "Siemens SINUMERIK 840D",
            ["Export.Kinematics"] = "Kinematics",
            ["Export.Kinematics4Axis"] = "4-Axis Rotary (X, Y, Z, C/A)",
            ["Export.Kinematics5Axis"] = "5-Axis Bevel (X, Y, Z, C/A + B)",
            ["Export.RotaryAxis"] = "Rotary axis",
            ["Export.RotaryAxisC"] = "C-axis (standard)",
            ["Export.RotaryAxisA"] = "A-axis",
            ["Export.FeedRate"] = "Feedrate (mm/min)",
            ["Export.LeadIn"] = "Lead-in (mm)",
            ["Export.LeadOut"] = "Lead-out (mm)",
            ["Export.PierceDelay"] = "Pierce delay (ms)",
            ["Export.SafeZ"] = "Safe Z (mm)",
            ["Export.MaxBevelAngle"] = "Max bevel angle (°)",
            ["Export.MaxBevelAngleTooltip"] = "Maximum head tilt angle for 5-axis bevel cutting (0°–89°).",
            ["Export.EmitToolpathJson"] = "Emit toolpath.json beside .nc file",
            ["Export.EmitToolpathJsonTooltip"] = "Writes machine-readable 3D contour, pierce, and motion metadata beside each G-code file.",
            ["Export.StocksToExport"] = "Stocks to export",
            ["Export.SelectAll"] = "Select all",
            ["Export.SelectNone"] = "Select none",
            ["Export.ExportStepFiles"] = "Export STEP files",
            ["Export.ExportGCodeFiles"] = "Export Laser G-Code",
            ["Export.ExportBothFiles"] = "Export STEP & Laser G-Code",
            ["Export.Exporting"] = "Exporting…",
            ["Export.FramePlusXStart"] = "Standard (+X axis, origin at bar start)",
            ["Export.FramePlusXEnd"] = "Chuck origin (+X axis, origin at bar end)",
            ["Export.FramePlusZStart"] = "Vertical CAM (+Z axis, origin at start)",

            // Import Parts dialog
            ["Import.Title"] = "Parts to nest",
            ["Import.AddFilesTooltip"] = "Add STEP or IGES part files (multi-select)",
            ["Import.AddFolder"] = "Add folder…",
            ["Import.AddFolderTooltip"] = "Scan a folder recursively for STEP and IGES parts",
            ["Import.ImportBom"] = "Import BOM…",
            ["Import.ImportBomTooltip"] = "Apply quantities from a BOM file to matching parts",
            ["Import.SplitAssembly"] = "Split assembly…",
            ["Import.SplitAssemblyTooltip"] = "Split a multi-body weldment STEP/IGES assembly into individual parts with automatic quantities",
            ["Import.QuickHint"] = "Click quantity to edit · 0 skips · drop files or folders",
            ["Import.SearchParts"] = "Search parts…",
            ["Import.SearchPartsTooltip"] = "Filter parts by name or profile",
            ["Import.ProfileFilterTooltip"] = "Filter by recognized profile",
            ["Import.RemovePartTooltip"] = "Remove part from list",
            ["Import.DecreaseQtyTooltip"] = "Decrease quantity",
            ["Import.EditQtyTooltip"] = "Click or double-click to edit quantity (0 = skip)",
            ["Import.IncreaseQtyTooltip"] = "Increase quantity",
            ["Import.ResetView"] = "Reset view",
            ["Import.AssembliesTimes"] = "Assemblies ×",
            ["Import.AssembliesTooltip"] = "Multiply every active part quantity by this number of assemblies",
            ["Import.Cancel"] = "Cancel",
            ["Import.Ok"] = "OK",

            // About dialog
            ["About.Title"] = "About Argent",
            ["About.Tagline"] = "Offline true-geometry 3D tube and profile nesting for laser cutting.",
            ["About.DeveloperHeading"] = "DEVELOPER",
            ["About.AuthorRole"] = "Mechanical Engineer · İzmir, Türkiye",
            ["About.LinkedIn"] = "LinkedIn",
            ["About.Email"] = "Email",
            ["About.GitHub"] = "GitHub",
            ["About.Copy"] = "Copy",
            ["About.CopyEmailTooltip"] = "Copy email address to clipboard",
            ["About.EmailCopied"] = "Email address copied to clipboard.",
            ["About.OpenFailed"] = "Could not open link:",
            ["About.LicenseHeading"] = "LICENSE & THIRD-PARTY NOTICES",
            ["About.ThirdPartySummary"] = "Includes Open CASCADE Technology (OCCT 8.0.1, LGPL-2.1 with Open CASCADE Exception) and OcctSharp (MIT). Full notices are bundled under worker/licenses/.",
            ["About.Close"] = "Close",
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
            ["Nav.About"] = "Hakkında",
            ["Nav.AboutTooltip"] = "Argent hakkında, geliştirici iletişim bilgileri ve lisans bildirimleri",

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
            ["Setup.RemnantMinTooltip"] = "En az bu uzunluktaki kalan parçalar hurda yerine yeniden kullanılabilir artık olarak rafa döner.",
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
            ["Setup.AddProfileOverride"] = "+ Stok profili ekle",
            ["Setup.PopulateFromImported"] = "İçe aktarılan parçalardan doldur",
            ["Setup.ColCategory"] = "Kategori",
            ["Setup.CategoryRectTube"] = "Kare / Dikdörtgen Profil",
            ["Setup.CategoryRoundPipe"] = "Yuvarlak Boru",
            ["Setup.CategoryChannel"] = "U Profil (NPU / UNP)",
            ["Setup.CategoryAngle"] = "L Köşebent",
            ["Setup.CategoryIBeam"] = "I / H Profil (IPE / HEA / HEB)",
            ["Setup.ObjectiveMinStocks"] = "En az boy sayısı",
            ["Setup.ObjectiveMaxRemnant"] = "En uzun tek parça artık",
            ["Setup.ColDimensions"] = "Ölçüler (mm)",
            ["Setup.ColMaterial"] = "Malzeme",
            ["Setup.ColLength"] = "Boy (mm)",
            ["Setup.ColCount"] = "Adet",
            ["Setup.Preview3D"] = "3B Önizleme",
            ["Setup.PreviewMeshCheck"] = "Dışa aktarımda 3B önizleme için görüntü ağı oluştur",
            ["Setup.NestAndExport"] = "Yerleştir ve Dışa Aktar",
            ["Setup.NestAndExportTooltip"] = "Yerleştirmeyi çalıştır ve hemen STEP dosyalarını dışa aktar",
            ["Setup.RunJob"] = "İşi Çalıştır",
            ["Setup.RecentJobs"] = "Son İşler",
            ["Setup.Load"] = "Yükle",

            // Run screen
            ["Run.Title"] = "İş çalışıyor",
            ["Run.StockSuffix"] = " mm stok · ",
            ["Run.KerfPrefix"] = " · kerf ",
            ["Run.Cancel"] = "İptal",
            ["Run.BackToSetup"] = "Kuruluma dön",
            ["Run.FailedTitle"] = "İş başarısız oldu",
            ["Run.CancelledNotice"] = "İş iptal edildi; tanıma çalışanı durduruldu.",

            // StockBar tooltips
            ["StockBar.StartGap"] = "Başlangıç payı",
            ["StockBar.HeadTrim"] = "Baş kesim (+ kerf)",
            ["StockBar.RightClamp"] = "Sağ mengene ölü bölgesi",
            ["StockBar.InterlockTooltip"] = "GEÇMELİ PROFİL (ayrı kesim) · öncekiyle {0} mm iç içe",
            ["StockBar.TailPieceTooltip"] = "KUYRUK · AYNADA SAĞLAM (ham 90° arka uç)",

            // Results screen
            ["Results.Title"] = "Sonuçlar",
            ["Results.ReturnRemnants"] = "Artıkları Rafa Geri Koy",
            ["Results.OpenHtmlReport"] = "HTML Raporu Aç",
            ["Results.PrintLabels"] = "Etiket Yazdır",
            ["Results.ExportCsv"] = "CSV Dışa Aktar",
            ["Results.LegendPart"] = "parça",
            ["Results.LegendWaste"] = "fire",
            ["Results.LegendSharedCut"] = "ortak kesim",
            ["Results.LegendInterlock"] = "geçmeli profil",
            ["Results.LegendStartGap"] = "başlangıç payı",
            ["Results.LegendHeadTrim"] = "baş kesim",
            ["Results.LegendRightClamp"] = "sağ mengene",
            ["Results.LegendRemnant"] = "kullanılabilir artık",
            ["Results.LegendTailPiece"] = "kuyruk parçası (aynada sağlam)",
            ["Results.LegendIntermediateScrap"] = "izole ara fire (düşen)",
            ["Results.LegendClampBoundary"] = "klemp sınırı",
            ["Results.CutAngles"] = "Kesim Açıları",
            ["Results.AngleNormal"] = "Eksen normali (0° = düz)",
            ["Results.AngleSaw"] = "Testere ayarı (90° = düz)",
            ["Results.AngleBoth"] = "Her ikisi (normal + testere)",
            ["Results.PricingPerKg"] = "Kg başına",
            ["Results.PricingPerMeter"] = "Metre başına",
            ["Results.StrategyComparison"] = "Strateji Karşılaştırması",
            ["Results.ColStrategy"] = "Strateji",
            ["Results.ColStocks"] = "Stoklar",
            ["Results.ColUtilization"] = "Verimlilik",
            ["Results.ColLongestRemnant"] = "En uzun artık",
            ["Results.ColStatus"] = "Durum",
            ["Results.StatusSelected"] = "Seçili",
            ["Results.ColInstance"] = "Parça",
            ["Results.ColLength"] = "Boy",
            ["Results.ColLeftCut"] = "Sol kesim",
            ["Results.ColRightCut"] = "Sağ kesim",
            ["Results.ColStart"] = "Başlangıç",
            ["Results.ColEnd"] = "Bitiş",
            ["Results.ColSharedCut"] = "Ortak kesim",
            ["Results.ColOrientation"] = "Yön",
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
            ["Preview.UnavailableHint"] = "Şimdi bir 3B önizleme oluşturun veya \"3B önizleme\" açık olarak dışa aktarıp Yenile'ye basın.",
            ["Preview.Generate"] = "3B Önizleme Oluştur",
            ["Preview.Generating"] = "3B ağ oluşturuluyor…",
            ["Preview.Stock"] = "Stok",
            ["Preview.WholeBar"] = "Tüm Boy",
            ["Preview.WholeBarTooltip"] = "Artık dahil tüm stok boyunu çerçevele.",
            ["Preview.ZoomToParts"] = "Parçalara Odaklan",
            ["Preview.ZoomToPartsTooltip"] = "İlk parçayı yakından çerçevele (delik ve oyuntuların okunabildiği yakınlık).",
            ["Preview.Reload"] = "Yenile",
            ["Preview.ReloadTooltip"] = "Çıktı klasöründen preview.json dosyasını yeniden yükle.",
            ["Preview.Regenerate"] = "Yeniden Oluştur",
            ["Preview.RegenerateTooltip"] = "Geçerli yerleştirme planından 3B önizleme ağını yeniden oluştur.",
            ["Preview.PrevPart"] = "Önceki Parça",
            ["Preview.PrevPartTooltip"] = "Bu stok boyundaki önceki yerleştirilen parçaya odaklan.",
            ["Preview.NextPart"] = "Sonraki Parça",
            ["Preview.NextPartTooltip"] = "Bu stok boyundaki sonraki yerleştirilen parçaya odaklan.",
            ["Preview.ColorByPart"] = "Parçaya göre renklendir",
            ["Preview.PlacedParts"] = "Yerleştirilen Parçalar",
            ["Preview.Parts"] = "Parçalar",
            ["Preview.TailNoticeTitle"] = "Klemp payı geri kazanımı aktif",

            // Export screen
            ["Export.Title"] = "Dışa Aktar",
            ["Export.Subtitle"] = "Aşağıdaki klasördeki plan.json dosyasından her stok boyu için STEP ve/veya Lazer G-Kodu dosyaları oluşturur.",
            ["Export.OutputFolder"] = "Çıktı Klasörü",
            ["Export.OpenFolder"] = "Klasörü Aç",
            ["Export.Format"] = "Dışa aktarım formatı",
            ["Export.FormatStep"] = "STEP (.step)",
            ["Export.FormatGCode"] = "Lazer G-Kodu (.nc + toolpath.json)",
            ["Export.FormatBoth"] = "STEP + Lazer G-Kodu",
            ["Export.CamFrame"] = "CAM koordinat sistemi / eksen",
            ["Export.LaserSettings"] = "Lazer G-Kodu ayarları",
            ["Export.LaserSettingsHint"] = ".nc çıktısı için boru lazer kinematiğini, post-processor lehçesini ve kesim parametrelerini yapılandırın.",
            ["Export.PostProcessor"] = "Post-processor",
            ["Export.PostGenericIso"] = "Genel ISO / Fanuc (.nc)",
            ["Export.PostBochuFscut"] = "Bochu FSCUT / TubePro",
            ["Export.PostSiemens840D"] = "Siemens SINUMERIK 840D",
            ["Export.Kinematics"] = "Kinematik",
            ["Export.Kinematics4Axis"] = "4 Eksen Döner (X, Y, Z, C/A)",
            ["Export.Kinematics5Axis"] = "5 Eksen Açılı / Bevel (X, Y, Z, C/A + B)",
            ["Export.RotaryAxis"] = "Döner eksen",
            ["Export.RotaryAxisC"] = "C ekseni (standart)",
            ["Export.RotaryAxisA"] = "A ekseni",
            ["Export.FeedRate"] = "İlerleme hızı (mm/dk)",
            ["Export.LeadIn"] = "Giriş yolu / Lead-in (mm)",
            ["Export.LeadOut"] = "Çıkış yolu / Lead-out (mm)",
            ["Export.PierceDelay"] = "Delme gecikmesi (ms)",
            ["Export.SafeZ"] = "Güvenli Z (mm)",
            ["Export.MaxBevelAngle"] = "Maks. açılı kesim / bevel (°)",
            ["Export.MaxBevelAngleTooltip"] = "5 eksen açılı kesim kafası için maksimum eğim açısı (0°–89°).",
            ["Export.EmitToolpathJson"] = ".nc dosyasının yanında toolpath.json oluştur",
            ["Export.EmitToolpathJsonTooltip"] = "Her G-kodu dosyasının yanında makine tarafından okunabilir 3B kontur, delme ve hareket verilerini yazar.",
            ["Export.StocksToExport"] = "Dışa aktarılacak stoklar",
            ["Export.SelectAll"] = "Tümünü Seç",
            ["Export.SelectNone"] = "Seçimi Temizle",
            ["Export.ExportStepFiles"] = "STEP Dosyalarını Dışa Aktar",
            ["Export.ExportGCodeFiles"] = "Lazer G-Kodu Dışa Aktar",
            ["Export.ExportBothFiles"] = "STEP ve Lazer G-Kodu Dışa Aktar",
            ["Export.Exporting"] = "Dışa aktarılıyor…",
            ["Export.FramePlusXStart"] = "Standart (+X ekseni, orijin boy başında)",
            ["Export.FramePlusXEnd"] = "Ayna orijini (+X ekseni, orijin boy sonunda)",
            ["Export.FramePlusZStart"] = "Dikey CAM (+Z ekseni, orijin başta)",

            // Import Parts dialog
            ["Import.Title"] = "Yerleştirilecek Parçalar",
            ["Import.AddFilesTooltip"] = "STEP veya IGES parça dosyaları ekle (çoklu seçim)",
            ["Import.AddFolder"] = "Klasör Ekle…",
            ["Import.AddFolderTooltip"] = "STEP ve IGES parçaları için bir klasörü alt klasörleriyle tara",
            ["Import.ImportBom"] = "BOM İçe Aktar…",
            ["Import.ImportBomTooltip"] = "Bir BOM dosyasındaki adetleri eşleşen parçalara uygula",
            ["Import.SplitAssembly"] = "Montaj Böl…",
            ["Import.SplitAssemblyTooltip"] = "Çok gövdeli kaynaklı STEP/IGES montajını otomatik adetlerle ayrı parçalara böl",
            ["Import.QuickHint"] = "Adet düzenlemek için tıklayın · 0 atlar · dosya veya klasör sürükleyin",
            ["Import.SearchParts"] = "Parça ara…",
            ["Import.SearchPartsTooltip"] = "Parçaları ada veya profile göre filtrele",
            ["Import.ProfileFilterTooltip"] = "Tanınan profile göre filtrele",
            ["Import.RemovePartTooltip"] = "Parçayı listeden kaldır",
            ["Import.DecreaseQtyTooltip"] = "Adedi azalt",
            ["Import.EditQtyTooltip"] = "Adet düzenlemek için tıklayın veya çift tıklayın (0 = atla)",
            ["Import.IncreaseQtyTooltip"] = "Adedi artır",
            ["Import.ResetView"] = "Görünümü Sıfırla",
            ["Import.AssembliesTimes"] = "Montaj ×",
            ["Import.AssembliesTooltip"] = "Her aktif parça adedini bu montaj sayısıyla çarp",
            ["Import.Cancel"] = "İptal",
            ["Import.Ok"] = "Tamam",

            // About dialog
            ["About.Title"] = "Argent Hakkında",
            ["About.Tagline"] = "Lazer kesim için çevrimdışı, gerçek geometrili 3B boru ve profil yerleştirme.",
            ["About.DeveloperHeading"] = "GELİŞTİRİCİ",
            ["About.AuthorRole"] = "Makine Mühendisi · İzmir, Türkiye",
            ["About.LinkedIn"] = "LinkedIn",
            ["About.Email"] = "E-posta",
            ["About.GitHub"] = "GitHub",
            ["About.Copy"] = "Kopyala",
            ["About.CopyEmailTooltip"] = "E-posta adresini panoya kopyala",
            ["About.EmailCopied"] = "E-posta adresi panoya kopyalandı.",
            ["About.OpenFailed"] = "Bağlantı açılamadı:",
            ["About.LicenseHeading"] = "LİSANS VE ÜÇÜNCÜ TARAF BİLDİRİMLERİ",
            ["About.ThirdPartySummary"] = "Open CASCADE Technology (OCCT 8.0.1, Open CASCADE İstisnası ile LGPL-2.1) ve OcctSharp (MIT) içerir. Tam bildirimler worker/licenses/ klasöründe yer alır.",
            ["About.Close"] = "Kapat",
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

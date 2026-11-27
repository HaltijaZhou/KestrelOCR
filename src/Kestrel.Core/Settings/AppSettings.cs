namespace Kestrel.Core.Settings;

public sealed class AppSettings
{
    public string ModelDirectory { get; set; } = GetDefaultModelDirectory();
    public string SelectedMirrorId { get; set; } = "modelscope";
    public int MaxCpuThreads { get; set; } = GetDefaultCpuThreads();
    public float LowConfidenceThreshold { get; set; } = 0.85f;
    public bool AutoOrientEnabled { get; set; } = true;
    public bool TableExportMergeWorkbook { get; set; } = true;

    public static string GetDefaultModelDirectory()
    {
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return Path.Combine(localAppData, "KestrelOCR", "models");
    }

    public static int GetDefaultCpuThreads() =>
        Math.Clamp(Environment.ProcessorCount / 2, 1, 4);

    public AppSettings Normalize()
    {
        if (string.IsNullOrWhiteSpace(ModelDirectory))
        {
            ModelDirectory = GetDefaultModelDirectory();
        }

        if (string.IsNullOrWhiteSpace(SelectedMirrorId))
        {
            SelectedMirrorId = "modelscope";
        }

        var maxCores = Math.Max(1, Environment.ProcessorCount);
        MaxCpuThreads = Math.Clamp(MaxCpuThreads <= 0 ? GetDefaultCpuThreads() : MaxCpuThreads, 1, maxCores);
        LowConfidenceThreshold = Math.Clamp(LowConfidenceThreshold, 0.50f, 0.99f);
        return this;
    }

    public AppSettings Clone() => new()
    {
        ModelDirectory = ModelDirectory,
        SelectedMirrorId = SelectedMirrorId,
        MaxCpuThreads = MaxCpuThreads,
        LowConfidenceThreshold = LowConfidenceThreshold,
        AutoOrientEnabled = AutoOrientEnabled,
        TableExportMergeWorkbook = TableExportMergeWorkbook
    };
}

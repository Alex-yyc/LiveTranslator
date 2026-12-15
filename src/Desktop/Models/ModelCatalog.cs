using System.IO;

namespace LiveTranslator;

internal sealed record ModelFile(string Name, long Size, string Sha256);

internal sealed record ModelSpec(string Id, string Name, string Usage, string Repo, string Revision,
    string Folder, params ModelFile[] Files)
{
    public long Size => Files.Sum(f => f.Size);
    public string Location(string root) => Path.Combine(root, Folder.Length == 0 ? Files[0].Name : Folder);
    public string FilePath(string root, ModelFile file) => Path.Combine(root, Folder, file.Name);
    public Uri Url(ModelFile file) => new($"https://huggingface.co/{Repo}/resolve/{Revision}/{file.Name}");
    public bool Present(string root) => Files.Any(f => File.Exists(FilePath(root, f)));
    public bool Complete(string root) => Files.All(f => Length(FilePath(root, f)) == f.Size);
    public static long Length(string path)
    {
        try { return new FileInfo(path).Length; }
        catch (IOException) { return -1; }
        catch (UnauthorizedAccessException) { return -1; }
    }

    public static string Format(long n) => n >= 1_000_000_000 ? $"{n / 1e9:0.00} GB" :
        n is > 0 and < 1_000_000 ? "< 1 MB" : $"{n / 1e6:0} MB";
}

internal static class ModelCatalog
{
    // Fixed revisions and the four inference files in each CTranslate2 directory.
    public static readonly ModelSpec English = new("en", "Whisper small.en", "手動英文",
        "Systran/faster-whisper-small.en", "d1d751a5f8271d482d14ca55d9e2deeebbae577f", "small.en",
        new("model.bin", 483545366, "62b2a45b05ee59acb4a5341b33ee35e041395d378d418a18acfe4c9e768ee37a"),
        new("config.json", 2657, "666a9605530ac1f61fa8177f3702b4dacec9966749e42610839fcc32661d5fae"),
        new("tokenizer.json", 2128466, "929c5252409436dce1b38a75d1abbcb5e132d170d8e324e4e04ed915fa2d22df"),
        new("vocabulary.txt", 422309, "ff77588746d3a2595d32ab5b69ffd7b95ce2441ac57533cb66fc3eb575a115cf"));

    public static readonly ModelSpec Multilingual = new("multi", "Whisper small", "日文、英日自動偵測",
        "Systran/faster-whisper-small", "536b0662742c02347bc0e980a01041f333bce120", "small",
        new("model.bin", 483546902, "3e305921506d8872816023e4c273e75d2419fb89b24da97b4fe7bce14170d671"),
        new("config.json", 2370, "b55496ac7940a7ae47d2c01eab40edfd8701feec1229d9cce3b40014383fb828"),
        new("tokenizer.json", 2203239, "fb7b63191e9bb045082c79fd742a3106a12c99513ab30df4a0d47fa6cb6fd0ab"),
        new("vocabulary.txt", 459861, "34ce3fe1c5041027b3f8d42912270993f986dbc4bb34cf27f951e34a1e453913"));

    public static readonly ModelSpec Standard = new("std", "Hy-MT3 1.8B", "標準模式",
        "tencent/Hy-MT3-1.8B-GGUF", "02969629feae5b30a9c084179517a5de188f8862", "",
        new ModelFile("Hy-MT3-1.8B-Q4_K_M.gguf", 1348432160, "bae6e591103654ff43ef0de7d1492f6e6df1f955505f6bb2cc52e86fc399a942"));

    public static readonly ModelSpec Large = new("hq", "Hy-MT3 7B", "高品質、省顯存共用",
        "tencent/Hy-MT3-7B-GGUF", "4447cb3fa166b0a9b7219fe942a7fa979ac46423", "",
        new ModelFile("Hy-MT3-7B-Q4_K_M.gguf", 5145531232, "e08a5098918c6615e1a84fbe714637237bfdc832e17761bdde4bb65878eb17c9"));

    public static readonly ModelSpec[] All = [English, Multilingual, Standard, Large];
    public static ModelSpec[] Required(int mode, int quality) =>
        [mode == 0 ? English : Multilingual, quality == 0 ? Standard : Large];
}

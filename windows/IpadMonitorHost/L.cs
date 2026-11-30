namespace IpadMonitorHost;

/// <summary>Czech / English texts. L.T("česky", "English") returns the one for the current language.</summary>
static class L
{
    public static bool En { get; private set; }
    public static event Action? Changed;

    public static string T(string cs, string en) => En ? en : cs;

    public static void Set(bool english)
    {
        if (En == english) return;
        En = english;
        Changed?.Invoke();
    }
}

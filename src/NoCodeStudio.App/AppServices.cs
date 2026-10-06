namespace NoCodeStudio.App;

/// <summary>アプリ全体で共有するサービス。</summary>
internal static class AppServices
{
    public static AppSettings Settings { get; private set; } = null!;
    public static Db Db { get; private set; } = null!;
    public static AppRepository Repo { get; private set; } = null!;
    public static DataService Data { get; private set; } = null!;
    public static Core.Notify.NotificationService Notifier { get; private set; } = null!;

    public static void Init(AppSettings settings)
    {
        Settings = settings;
        Db = new Db(settings.ConnectionString);
        Repo = new AppRepository(Db);
        Data = new DataService(Db);
        Notifier = new Core.Notify.NotificationService(Db, Repo);
        Data.Observer = Notifier;
    }

    /// <summary>PropertyGrid のドロップダウン用に、アプリ内のデザイン名を引けるようにする。</summary>
    public static void BindDesignNames(AppDef app)
        => DesignContext.DesignNames = kind => Repo.ListDesigns(app.Id, kind).Select(d => d.Name).ToList();
}

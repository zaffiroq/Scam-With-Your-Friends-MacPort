using System;
using System.Collections;
using System.Reflection;
using Metater.Persistence;
using UnityEngine;

// The game's internal loader owns the textures and invalidates edited
// wallpapers. Use that same loader on the first opening of the desktop.
public static class MacDesktop {
    const BindingFlags Instance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    public static void SetCursor(Component desktop, bool visible) {
        // RequireCursor owns the game's cursor and look blocker. Let its own
        // OnDisable and OnEnable remove and restore those registrations.
        var cursor = desktop.GetComponent("RequireCursor") as Behaviour;
        if (cursor) cursor.enabled = visible;
        if (MacFrames.Measuring) Debug.Log($"[Frames] Desktop input visible={visible} requireCursor={cursor && cursor.enabled}");
    }

    public static void Prepare(MonoBehaviour host, Component desktop) {
        if (desktop) host.StartCoroutine(Warm(host, desktop));
    }

    static IEnumerator Warm(MonoBehaviour host, Component desktop) {
        var type = desktop.GetType();
        var workspace = host.GetType().GetProperty("BoundWorkspace", Instance);
        while (desktop && !desktop.gameObject.activeInHierarchy && workspace.GetValue(host) == null)
            yield return null;
        if (!desktop || desktop.gameObject.activeInHierarchy) yield break;
        var assetsField = type.GetField("m_assets", Instance);
        if (assetsField.GetValue(desktop) != null) yield break;
        var loaderType = assetsField.FieldType;
        var root = type.GetProperty("StreamingRoot", Instance).GetValue(desktop);
        var loader = Activator.CreateInstance(loaderType, Instance, null, new[] { root }, null);
        assetsField.SetValue(desktop, loader);
        type.GetMethod("LoadBackgrounds", Instance).Invoke(desktop, null);
        var manifest = type.GetField("m_backgroundManifest", Instance).GetValue(desktop);
        if (manifest != null) {
            string fallback = (string)manifest.GetType().GetField("defaultBackgroundId").GetValue(manifest);
            var selected = MetaSave.File?.GetString("KolkataOS.SelectedBackground", fallback);
            var background = type.GetMethod("FindBackground", Instance).Invoke(desktop,
                new object[] { string.IsNullOrWhiteSpace(selected) ? fallback : selected });
            if (background != null)
                loaderType.GetMethod("LoadBackgroundTexture", Instance).Invoke(loader, new[] { background });
        }
        yield return null;
        if (!desktop || desktop.gameObject.activeInHierarchy) yield break;
        type.GetMethod("LoadApplications", Instance).Invoke(desktop, null);
        var apps = (IList)type.GetField("m_appDefinitions", Instance).GetValue(desktop);
        var loadImage = loaderType.GetMethod("LoadIconTexture", Instance);
        var loadVector = loaderType.GetMethod("LoadIcon", Instance);
        var appType = apps.GetType().GetGenericArguments()[0];
        var path = appType.GetField("iconPath");
        var resource = appType.GetField("iconResource");
        var svg = appType.GetField("iconSvg");
        int count = 0;
        for (int i = 0; i < apps.Count; ++i) {
            if (!desktop || desktop.gameObject.activeInHierarchy) yield break;
            var app = apps[i];
            var image = path.GetValue(app) as string;
            if (string.IsNullOrEmpty(image) || loadImage.Invoke(loader, new object[] { image }) == null)
                loadVector.Invoke(loader, new[] { resource.GetValue(app), svg.GetValue(app) });
            if (++count % 2 == 0) yield return null;
        }
        if (MacFrames.Measuring) Debug.Log($"[Frames] Prepared desktop icons={count}");
    }
}

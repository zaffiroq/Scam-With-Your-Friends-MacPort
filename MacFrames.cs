using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.SceneManagement;

// Only collect timing data when explicitly requested. The gameplay hooks run
// even without diagnostics, so the same build can be started from Finder.
public static class MacFrames {
    public static bool Measuring { get; private set; }
    public static Camera MenuCamera { get; private set; }
    static Component menu;
    static Camera playerCamera;
    static bool restoreCamera;
    static string stage;
    static double previous;
    static int collections;
    static readonly List<double> samples = new List<double>(720);
    static readonly FrameTiming[] timing = new FrameTiming[1];
    static ulong lastFrame;
    static double cpu, gpu;
    static int cpuCount, gpuCount, slow, missed;
    static double total, peak;
    static bool opening;
    static int checkReturn;

    public static void Initialize() {
        Measuring = Array.IndexOf(Environment.GetCommandLineArgs(), "-scamMeasure") >= 0;
        if (!Measuring) return;
        Debug.Log("[Frames] Unity frame timing available=" + FrameTimingManager.IsFeatureEnabled());
        Application.onBeforeRender += Sample;
        Application.quitting += Report;
        SceneManager.activeSceneChanged += (oldScene, newScene) => {
            if (stage != "menu") Change(null);
        };
    }

    public static void MenuOpened(Component handler) {
        menu = handler;
        var view = menu.transform.Find("Camera (1)");
        MenuCamera = view ? view.GetComponent<Camera>() : null;
        var main = menu.transform.parent?.Find("Main Camera");
        playerCamera = main ? main.GetComponent<Camera>() : null;
        // DisableMainCamera normally handles this. Only suppress a second
        // full-screen view if both cameras actually target the same display.
        restoreCamera = MenuCamera && MenuCamera.isActiveAndEnabled && playerCamera &&
            playerCamera.isActiveAndEnabled && !playerCamera.targetTexture && !MenuCamera.targetTexture &&
            playerCamera.targetDisplay == MenuCamera.targetDisplay && playerCamera.rect == MenuCamera.rect;
        if (restoreCamera) playerCamera.enabled = false;
        if (Measuring) {
            Debug.Log($"[Frames] Menu cameras={Camera.allCamerasCount} duplicate={restoreCamera} view={MenuCamera != null}");
            Change("menu");
        }
    }

    public static void MenuClosed(Component handler) {
        if (handler != menu) return;
        if (restoreCamera && playerCamera) playerCamera.enabled = true;
        restoreCamera = false;
        menu = null;
        MenuCamera = null;
        playerCamera = null;
        if (Measuring) Change(null);
    }

    public static void EnterComputer() {
        if (!Measuring) return;
        opening = true;
        Change("enter");
    }

    public static void DesktopVisible(bool visible) {
        if (!Measuring) return;
        if (!visible) {
            opening = false;
            if (stage == "desktop" || stage == "enter") {
                Change(null);
                checkReturn = 2;
            }
        } else if (opening) {
            Debug.Log("[Frames] Desktop shown");
        }
    }

    public static void DesktopReady() {
        if (Measuring) Debug.Log("[Frames] Desktop built");
    }

    public static void ComputerReady() {
        if (!Measuring || !opening) return;
        opening = false;
        Change("desktop");
    }

    static void Change(string next) {
        if (stage == next) return;
        Report();
        stage = next;
        previous = Time.realtimeSinceStartupAsDouble;
        collections = GC.CollectionCount(0);
    }

    static void Sample() {
        if (checkReturn > 0 && --checkReturn == 0) {
            var camera = Camera.main;
            Debug.Log($"[Frames] Computer exit mainCamera={camera != null} enabled={camera && camera.isActiveAndEnabled} " +
                $"target={(camera && camera.targetTexture ? "texture" : "display")} cursor={Cursor.visible} lock={Cursor.lockState}");
        }
        if (stage == null) return;
        double now = Time.realtimeSinceStartupAsDouble;
        double elapsed = (now - previous) * 1000;
        previous = now;
        if (elapsed <= 0) return;
        samples.Add(elapsed);
        total += elapsed;
        peak = Math.Max(peak, elapsed);
        if (elapsed > 18) missed++;
        if (elapsed > 33.4) slow++;
        if (FrameTimingManager.IsFeatureEnabled()) {
            FrameTimingManager.CaptureFrameTimings();
            if (FrameTimingManager.GetLatestTimings(1, timing) != 0 && timing[0].frameStartTimestamp != lastFrame) {
                lastFrame = timing[0].frameStartTimestamp;
                if (timing[0].cpuMainThreadFrameTime > 0) {
                    cpu += timing[0].cpuMainThreadFrameTime;
                    cpuCount++;
                }
                if (timing[0].gpuFrameTime > 0) {
                    gpu += timing[0].gpuFrameTime;
                    gpuCount++;
                }
            }
        }
        if (stage != "enter" && total >= 10000) Report();
    }

    static void Report() {
        if (samples.Count == 0) return;
        samples.Sort();
        double p95 = samples[(int)Math.Ceiling(samples.Count * 0.95) - 1];
        double p99 = samples[(int)Math.Ceiling(samples.Count * 0.99) - 1];
        string main = cpuCount == 0 ? "n/a" : (cpu / cpuCount).ToString("F2");
        string metal = gpuCount == 0 ? "n/a" : (gpu / gpuCount).ToString("F2");
        Debug.Log($"[Frames] stage={stage} frames={samples.Count} durationMs={total:F0} fps={1000 * samples.Count / total:F1} " +
            $"p95Ms={p95:F2} p99Ms={p99:F2} maxMs={peak:F2} over18={missed} over33={slow} " +
            $"mainMs={main} gpuMs={metal} gc={GC.CollectionCount(0) - collections} screen={Screen.width}x{Screen.height}");
        samples.Clear();
        total = peak = cpu = gpu = 0;
        missed = slow = cpuCount = gpuCount = 0;
        collections = GC.CollectionCount(0);
    }
}

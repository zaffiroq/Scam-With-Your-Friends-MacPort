using System;
using System.Collections.Generic;
using UnityEngine;

// Only change the presentation of local scenery. The game's floor streaming
// still owns forceRenderingOff, and networked objects and colliders stay live.
public static class RoomVisibility {
    const string Breakroom = "<-------- BREAKROOM -------->";
    const string Meeting = "<-------- MEETING ROOM -------->";
    const string Props = "<-------- PROPS -------->";
    const string Ambience = "<-------- AMBIENCE -------->";
    static readonly List<Room> rooms = new List<Room>();
    static Component owner;
    static Light stairLight;
    static Bounds stairwell;
    static bool lightHeld;
    static readonly bool measure = Array.IndexOf(Environment.GetCommandLineArgs(), "-scamMeasure") >= 0;

    sealed class Room {
        public Bounds bounds;
        public Component door;
        public Func<bool> isOpen;
        public readonly List<Renderer> scenery = new List<Renderer>();
        public readonly List<Renderer> hidden = new List<Renderer>();
        public float closeAfter;

        public void Show() {
            foreach (var renderer in hidden)
                if (renderer) renderer.enabled = true;
            hidden.Clear();
        }

        public void Update(Vector3? observer, Camera camera) {
            if (!door || !observer.HasValue || isOpen()) {
                closeAfter = Time.unscaledTime + 0.6f;
                Show();
                return;
            }
            if (bounds.Contains(observer.Value) || (camera && bounds.Contains(camera.transform.position)) ||
                Time.unscaledTime < closeAfter) {
                Show();
                return;
            }
            if (hidden.Count != 0) return;
            foreach (var renderer in scenery) {
                if (!renderer || !renderer.enabled || !bounds.Contains(renderer.bounds.center)) continue;
                renderer.enabled = false;
                hidden.Add(renderer);
            }
        }
    }

    static void AddRoom(Transform map, Transform volumes, int floor, string roomName, string doorName) {
        var area = volumes.Find("Floor " + floor + " " + roomName);
        var entrance = map.Find(Breakroom + "/" + doorName);
        if (!area || !entrance) return;
        var volume = area.GetComponent<OcclusionArea>();
        var door = entrance.GetComponent("Door");
        if (!volume || !door) return;
        var getter = door.GetType().GetProperty("IsOpen")?.GetGetMethod();
        if (getter == null) return;
        var bounds = new Bounds(area.TransformPoint(volume.center), volume.size);
        bounds.Expand(new Vector3(0.5f, 0.6f, 0.5f));
        var room = new Room {
            bounds = bounds,
            door = door,
            isOpen = (Func<bool>)Delegate.CreateDelegate(typeof(Func<bool>), door, getter)
        };
        // The room groups include doors, signs and interactive appliances.
        // Restrict culling to the furniture and fixture hierarchies.
        var furniture = map.Find(roomName == "Breakroom" ? Breakroom : Meeting);
        if (furniture) {
            foreach (Transform item in furniture) {
                if (item.name.Contains("Chairs") || item.name.StartsWith("w-Cabinets", StringComparison.Ordinal))
                    room.scenery.AddRange(item.GetComponentsInChildren<MeshRenderer>(true));
            }
        }
        var props = map.Find(Props);
        if (props) {
            foreach (Transform item in props) {
                if ((item.name.StartsWith("Plant", StringComparison.Ordinal) ||
                     item.name.StartsWith("fan", StringComparison.Ordinal)) && bounds.Contains(item.position))
                    room.scenery.AddRange(item.GetComponentsInChildren<MeshRenderer>(true));
            }
        }
        var fixtures = map.Find(Ambience + "/Area Lights");
        if (fixtures) {
            foreach (Transform item in fixtures)
                if (bounds.Contains(item.position))
                    room.scenery.AddRange(item.GetComponentsInChildren<MeshRenderer>(true));
        }
        rooms.Add(room);
    }

    // The first floor has the only active directional light. Its identical
    // counterparts on the upper floors are inactive in the shipped scene.
    static void FindStairLight(Transform root, Transform volumes) {
        var area = volumes.Find("Stairwell and Landing Camera Space");
        var source = root.Find("Map 1/Light");
        if (!area || !source) return;
        var volume = area.GetComponent<OcclusionArea>();
        var light = source.GetComponent<Light>();
        if (!volume || !light || light.type != LightType.Directional || !light.gameObject.activeInHierarchy) return;
        stairLight = light;
        stairwell = new Bounds(area.TransformPoint(volume.center), volume.size);
        // Include the entrance thresholds while the camera follows the player.
        stairwell.Expand(new Vector3(1f, 0.6f, 1f));
    }

    static void UpdateStairLight(Vector3? observer, Camera camera, bool firstFloorVisible) {
        if (!stairLight) return;
        bool inside = observer.HasValue && (stairwell.Contains(observer.Value) ||
            (camera && stairwell.Contains(camera.transform.position)));
        bool hold = inside && !firstFloorVisible;
        if (hold) {
            if (!stairLight.enabled) stairLight.enabled = true;
        } else if (lightHeld && !firstFloorVisible) {
            stairLight.enabled = false;
        }
        if (measure && lightHeld != hold)
            Debug.Log($"[MacPort] Stairwell light held={hold} firstFloor={firstFloorVisible} enabled={stairLight.enabled} observer={observer}");
        lightHeld = hold;
    }

    public static void Refresh(Component streaming, Vector3? observer, bool firstFloorVisible) {
        if (owner != streaming) {
            Restore();
            owner = streaming;
            var root = streaming.transform;
            var volumes = root.Find("Occlusion View Volumes");
            if (!volumes) return;
            FindStairLight(root, volumes);
            for (int floor = 1; floor <= 4; ++floor) {
                var map = root.Find("Map " + floor);
                if (!map) continue;
                AddRoom(map, volumes, floor, "Breakroom", "Door");
                AddRoom(map, volumes, floor, "Meeting Room", "BossesDoor");
            }
            int count = 0;
            foreach (var room in rooms) count += room.scenery.Count;
            Debug.Log($"[MacPort] Room visibility initialized, rooms={rooms.Count} renderers={count} stairLight={stairLight != null}");
        }
        var menuCamera = MacFrames.MenuCamera;
        var camera = menuCamera && menuCamera.isActiveAndEnabled ? menuCamera : Camera.main;
        if (camera && camera == menuCamera) observer = camera.transform.position;
        UpdateStairLight(observer, camera, firstFloorVisible);
        foreach (var room in rooms) room.Update(observer, camera);
    }

    public static void Restore() {
        foreach (var room in rooms) room.Show();
        rooms.Clear();
        stairLight = null;
        lightHeld = false;
        owner = null;
    }
}

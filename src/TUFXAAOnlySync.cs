using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;

namespace TUFXAAOnly
{
    /// <summary>
    /// Soft-bound companion plugin for TUFX-AAOnly.
    ///
    /// TUFX persists per-scene profile names in each save's <c>TUFXGameSettings</c> node
    /// inside <c>persistent.sfs</c> / <c>quicksave.sfs</c>, ignoring subsequent ModuleManager
    /// updates to <c>TUFX_CONFIGURATION[Default]</c>. This addon automatically migrates
    /// existing saves (and quicksaves/reverts) so Flight uses <c>Agent-AA-Only-Flight</c>
    /// (TAA on Camera 00, SMAA High on ScaledCamera) while Map, Editor, Space Center,
    /// Tracking Station, IVA, and Main Menu stay on <c>Agent-AA-Only</c> (SMAA High, no TAA).
    /// </summary>
    [KSPAddon(KSPAddon.Startup.Instantly, true)]
    public sealed class TUFXAAOnlySync : MonoBehaviour
    {
        private const string LogPrefix = "[TUFX-AAOnly]";
        private const string NonFlightProfileName = "Agent-AA-Only";
        private const string FlightProfileName = "Agent-AA-Only-Flight";

        private static readonly HashSet<string> StockDefaultProfiles = new HashSet<string>(StringComparer.Ordinal)
        {
            "Default-Empty",
            "Default-MainMenu",
            "Default-KSC",
            "Default-Editor",
            "Default-Flight",
            "Default-Tracking",
            "Default-Internal"
        };

        private enum SceneKind
        {
            Unknown,
            MainMenu,
            SpaceCenter,
            Editor,
            Flight,
            Map,
            Internal,
            TrackingStation
        }

        private static bool reflectionInitialized;
        private static bool tufxAvailable;

        private static Type loaderType;
        private static Type settingsType;
        private static Type sceneEnumType;
        private static Type profileType;
        private static Type ppLayerType;
        private static Type aaEnumType;

        private static FieldInfo loaderInstanceField;
        private static PropertyInfo loaderProfilesProp;
        private static PropertyInfo loaderCurrentProfileNameProp;
        private static MethodInfo loaderApplyProfileMethod;
        private static MethodInfo loaderApplyProfileToCameraMethod;

        private static FieldInfo flightProfileField;
        private static FieldInfo ivaProfileField;
        private static FieldInfo mapProfileField;
        private static FieldInfo editorProfileField;
        private static FieldInfo kscProfileField;
        private static FieldInfo trackingProfileField;

        private static FieldInfo ppLayerAaModeField;
        private static MethodInfo ppLayerResetHistoryMethod;

        private static object sceneEnumMainMenu;
        private static object sceneEnumSpaceCenter;
        private static object sceneEnumEditor;
        private static object sceneEnumFlight;
        private static object sceneEnumMap;
        private static object sceneEnumInternal;
        private static object sceneEnumTrackingStation;

        private static object aaEnumSmaa;
        private static object aaEnumTaa;

        private Game lastSyncedGame;
        private bool pendingSaveSync;
        private SceneKind lastAppliedScene = SceneKind.Unknown;
        private string lastLoggedSummary = string.Empty;
        private Coroutine deferredVerifyCoroutine;

        private void Awake()
        {
            DontDestroyOnLoad(gameObject);
        }

        private void Start()
        {
            GameEvents.onGameStateCreated.Add(OnGameStateCreated);
            GameEvents.onGameStateLoad.Add(OnGameStateLoad);
            GameEvents.onGameStatePostLoad.Add(OnGameStatePostLoad);
            GameEvents.onLevelWasLoaded.Add(OnLevelWasLoaded);
            GameEvents.onLevelWasLoadedGUIReady.Add(OnLevelWasLoadedGuiReady);
            GameEvents.OnCameraChange.Add(OnCameraChange);
            GameEvents.OnMapEntered.Add(OnMapEntered);
            GameEvents.OnMapExited.Add(OnMapExited);
        }

        public void ModuleManagerPostLoad()
        {
            if (EnsureReflectionInitialized())
            {
                Debug.Log($"{LogPrefix} TUFXAAOnlySync initialized (Flight={FlightProfileName} [TAA], other scenes={NonFlightProfileName} [SMAA High]).");
            }
        }

        private void OnDestroy()
        {
            GameEvents.onGameStateCreated.Remove(OnGameStateCreated);
            GameEvents.onGameStateLoad.Remove(OnGameStateLoad);
            GameEvents.onGameStatePostLoad.Remove(OnGameStatePostLoad);
            GameEvents.onLevelWasLoaded.Remove(OnLevelWasLoaded);
            GameEvents.onLevelWasLoadedGUIReady.Remove(OnLevelWasLoadedGuiReady);
            GameEvents.OnCameraChange.Remove(OnCameraChange);
            GameEvents.OnMapEntered.Remove(OnMapEntered);
            GameEvents.OnMapExited.Remove(OnMapExited);
        }

        private void OnGameStateCreated(Game game)
        {
            if (game == null)
            {
                return;
            }

            pendingSaveSync = true;
            if (SyncSaveSettings(game))
            {
                lastSyncedGame = game;
                pendingSaveSync = false;
            }
        }

        private void OnGameStateLoad(ConfigNode node)
        {
            pendingSaveSync = true;
        }

        private void OnGameStatePostLoad(ConfigNode node)
        {
            pendingSaveSync = true;
            if (HighLogic.CurrentGame != null && SyncSaveSettings(HighLogic.CurrentGame))
            {
                lastSyncedGame = HighLogic.CurrentGame;
                pendingSaveSync = false;
            }
        }

        private void OnLevelWasLoaded(GameScenes scene)
        {
            lastLoggedSummary = string.Empty;
            SyncCurrentGameIfNeeded();
            VerifyAndApplyCurrentScene(resetTaaHistory: scene == GameScenes.FLIGHT);
            ScheduleDeferredVerify(resetTaaHistory: scene == GameScenes.FLIGHT);
        }

        private void OnLevelWasLoadedGuiReady(GameScenes scene)
        {
            SyncCurrentGameIfNeeded();
            VerifyAndApplyCurrentScene(resetTaaHistory: false);
        }

        private void OnCameraChange(CameraManager.CameraMode newMode)
        {
            bool returningToFlight = newMode == CameraManager.CameraMode.Flight && lastAppliedScene != SceneKind.Flight;
            SyncCurrentGameIfNeeded();
            VerifyAndApplyCurrentScene(resetTaaHistory: returningToFlight);
            if (newMode == CameraManager.CameraMode.Flight || newMode == CameraManager.CameraMode.Map)
            {
                ScheduleDeferredVerify(resetTaaHistory: returningToFlight);
            }
        }

        private void OnMapEntered()
        {
            SyncCurrentGameIfNeeded();
            VerifyAndApplyCurrentScene(resetTaaHistory: false);
        }

        private void OnMapExited()
        {
            SyncCurrentGameIfNeeded();
            VerifyAndApplyCurrentScene(resetTaaHistory: true);
            ScheduleDeferredVerify(resetTaaHistory: true);
        }

        private void ScheduleDeferredVerify(bool resetTaaHistory)
        {
            if (!isActiveAndEnabled)
            {
                return;
            }

            if (deferredVerifyCoroutine != null)
            {
                StopCoroutine(deferredVerifyCoroutine);
            }

            deferredVerifyCoroutine = StartCoroutine(VerifyNextFrameCoroutine(resetTaaHistory));
        }

        private IEnumerator VerifyNextFrameCoroutine(bool resetTaaHistory)
        {
            yield return null;
            deferredVerifyCoroutine = null;
            SyncCurrentGameIfNeeded();
            VerifyAndApplyCurrentScene(resetTaaHistory);
        }

        private void SyncCurrentGameIfNeeded()
        {
            Game currentGame = HighLogic.CurrentGame;
            if (currentGame == null)
            {
                return;
            }

            if (!pendingSaveSync && ReferenceEquals(currentGame, lastSyncedGame))
            {
                return;
            }

            if (SyncSaveSettings(currentGame))
            {
                lastSyncedGame = currentGame;
                pendingSaveSync = false;
            }
        }

        private bool SyncSaveSettings(Game game)
        {
            if (game == null || game.Parameters == null || !EnsureReflectionInitialized())
            {
                return false;
            }

            object loader = loaderInstanceField.GetValue(null);
            IDictionary profiles = loader != null ? loaderProfilesProp.GetValue(loader, null) as IDictionary : null;
            if (profiles == null || !profiles.Contains(FlightProfileName) || !profiles.Contains(NonFlightProfileName))
            {
                return false;
            }

            GameParameters.CustomParameterNode settings = game.Parameters.CustomParams(settingsType);
            if (settings == null)
            {
                return false;
            }

            bool changed = false;
            string oldFlight = flightProfileField.GetValue(settings) as string;
            string newFlight = NormalizeFlightProfile(oldFlight, profiles);
            if (!string.Equals(oldFlight, newFlight, StringComparison.Ordinal))
            {
                flightProfileField.SetValue(settings, newFlight);
                changed = true;
            }

            changed |= SyncNonFlightField(settings, mapProfileField, profiles);
            changed |= SyncNonFlightField(settings, editorProfileField, profiles);
            changed |= SyncNonFlightField(settings, kscProfileField, profiles);
            changed |= SyncNonFlightField(settings, trackingProfileField, profiles);
            changed |= SyncNonFlightField(settings, ivaProfileField, profiles);

            if (changed)
            {
                string saveTitle = string.IsNullOrEmpty(game.Title) ? "<unnamed>" : game.Title;
                Debug.Log(
                    $"{LogPrefix} Synced TUFXGameSettings for save '{saveTitle}': " +
                    $"Flight='{oldFlight ?? "<null>"}'->'{newFlight}', " +
                    $"Map='{mapProfileField.GetValue(settings)}', " +
                    $"Editor='{editorProfileField.GetValue(settings)}', " +
                    $"KSC='{kscProfileField.GetValue(settings)}', " +
                    $"Tracking='{trackingProfileField.GetValue(settings)}', " +
                    $"IVA='{ivaProfileField.GetValue(settings)}'.");
            }

            return true;
        }

        private static string NormalizeFlightProfile(string current, IDictionary profiles)
        {
            if (string.IsNullOrWhiteSpace(current)
                || !profiles.Contains(current)
                || string.Equals(current, NonFlightProfileName, StringComparison.Ordinal)
                || StockDefaultProfiles.Contains(current))
            {
                return FlightProfileName;
            }

            return current;
        }

        private static bool SyncNonFlightField(object settings, FieldInfo field, IDictionary profiles)
        {
            string current = field.GetValue(settings) as string;
            if (string.IsNullOrWhiteSpace(current)
                || !profiles.Contains(current)
                || string.Equals(current, FlightProfileName, StringComparison.Ordinal)
                || StockDefaultProfiles.Contains(current))
            {
                if (!string.Equals(current, NonFlightProfileName, StringComparison.Ordinal))
                {
                    field.SetValue(settings, NonFlightProfileName);
                    return true;
                }
            }

            return false;
        }

        private void VerifyAndApplyCurrentScene(bool resetTaaHistory)
        {
            if (!EnsureReflectionInitialized())
            {
                return;
            }

            SceneKind scene = ResolveCurrentScene();
            if (scene == SceneKind.Unknown)
            {
                return;
            }

            object loader = loaderInstanceField.GetValue(null);
            if (loader == null)
            {
                return;
            }

            IDictionary profiles = loaderProfilesProp.GetValue(loader, null) as IDictionary;
            if (profiles == null || profiles.Count == 0)
            {
                return;
            }

            string expectedProfileName = GetExpectedProfileName(scene);
            if (string.IsNullOrEmpty(expectedProfileName) || !profiles.Contains(expectedProfileName))
            {
                return;
            }

            object expectedProfileObj = profiles[expectedProfileName];
            string activeProfileName = loaderCurrentProfileNameProp.GetValue(loader, null) as string;

            Camera primaryCam = GetPrimaryCameraForScene(scene);
            Camera scaledCam = ScaledCamera.Instance != null ? ScaledCamera.Instance.cam : null;

            bool needsReapply = !string.Equals(activeProfileName, expectedProfileName, StringComparison.Ordinal);

            if (scene == SceneKind.Flight && string.Equals(expectedProfileName, FlightProfileName, StringComparison.Ordinal))
            {
                if (primaryCam != null && !HasExpectedAntialiasing(primaryCam, aaEnumTaa))
                {
                    needsReapply = true;
                }
                if (scaledCam != null && !HasExpectedAntialiasing(scaledCam, aaEnumSmaa))
                {
                    needsReapply = true;
                }
            }
            else if (scene != SceneKind.Flight && string.Equals(expectedProfileName, NonFlightProfileName, StringComparison.Ordinal))
            {
                Camera mainCam = Camera.main;
                if (primaryCam != null && !HasExpectedAntialiasing(primaryCam, aaEnumSmaa))
                {
                    needsReapply = true;
                }
                if (mainCam != null && mainCam != primaryCam && !HasExpectedAntialiasing(mainCam, aaEnumSmaa))
                {
                    needsReapply = true;
                }
                if (scaledCam != null && !HasExpectedAntialiasing(scaledCam, aaEnumSmaa))
                {
                    needsReapply = true;
                }
            }

            if (needsReapply)
            {
                object sceneEnumObj = ToTufxSceneEnum(scene);
                if (sceneEnumObj != null)
                {
                    loaderApplyProfileMethod.Invoke(loader, new[] { expectedProfileObj, sceneEnumObj });
                }

                // Fallback: if Flight Camera 00 was not Camera.main during TUFX's ApplyProfile pass,
                // apply the profile directly to FlightCamera's primary camera as well.
                if (scene == SceneKind.Flight
                    && primaryCam != null
                    && primaryCam != Camera.main
                    && loaderApplyProfileToCameraMethod != null
                    && !HasExpectedAntialiasing(primaryCam, aaEnumTaa))
                {
                    loaderApplyProfileToCameraMethod.Invoke(loader, new object[] { primaryCam, expectedProfileObj, true, true });
                }
            }

            if (resetTaaHistory
                && scene == SceneKind.Flight
                && primaryCam != null
                && string.Equals(expectedProfileName, FlightProfileName, StringComparison.Ordinal))
            {
                ResetLayerHistory(primaryCam);
            }

            lastAppliedScene = scene;

            string primaryAa = DescribeCameraAa(primaryCam);
            string scaledAa = DescribeCameraAa(scaledCam);
            string summary =
                $"scene={scene}, profile='{loaderCurrentProfileNameProp.GetValue(loader, null)}', " +
                $"primary={primaryAa}, scaled={scaledAa}";
            if (!string.Equals(summary, lastLoggedSummary, StringComparison.Ordinal))
            {
                lastLoggedSummary = summary;
                Debug.Log($"{LogPrefix} Verified {summary}");
            }
        }

        private static string GetExpectedProfileName(SceneKind scene)
        {
            if (scene == SceneKind.MainMenu)
            {
                return NonFlightProfileName;
            }

            Game currentGame = HighLogic.CurrentGame;
            if (currentGame != null && currentGame.Parameters != null)
            {
                GameParameters.CustomParameterNode settings = currentGame.Parameters.CustomParams(settingsType);
                if (settings != null)
                {
                    switch (scene)
                    {
                        case SceneKind.Flight:
                            return flightProfileField.GetValue(settings) as string;
                        case SceneKind.Map:
                            return mapProfileField.GetValue(settings) as string;
                        case SceneKind.Editor:
                            return editorProfileField.GetValue(settings) as string;
                        case SceneKind.SpaceCenter:
                            return kscProfileField.GetValue(settings) as string;
                        case SceneKind.TrackingStation:
                            return trackingProfileField.GetValue(settings) as string;
                        case SceneKind.Internal:
                            return ivaProfileField.GetValue(settings) as string;
                    }
                }
            }

            return scene == SceneKind.Flight ? FlightProfileName : NonFlightProfileName;
        }

        private static SceneKind ResolveCurrentScene()
        {
            switch (HighLogic.LoadedScene)
            {
                case GameScenes.MAINMENU:
                    return SceneKind.MainMenu;
                case GameScenes.SPACECENTER:
                    return SceneKind.SpaceCenter;
                case GameScenes.EDITOR:
                    return SceneKind.Editor;
                case GameScenes.TRACKSTATION:
                    return SceneKind.TrackingStation;
                case GameScenes.FLIGHT:
                    if (MapView.MapIsEnabled)
                    {
                        return SceneKind.Map;
                    }

                    CameraManager camMgr = CameraManager.Instance;
                    if (camMgr != null)
                    {
                        CameraManager.CameraMode mode = camMgr.currentCameraMode;
                        if (mode == CameraManager.CameraMode.Map)
                        {
                            return SceneKind.Map;
                        }

                        if (mode == CameraManager.CameraMode.IVA || mode == CameraManager.CameraMode.Internal)
                        {
                            return SceneKind.Internal;
                        }
                    }

                    return SceneKind.Flight;
                default:
                    return SceneKind.Unknown;
            }
        }

        private static Camera GetPrimaryCameraForScene(SceneKind scene)
        {
            if (scene == SceneKind.Flight)
            {
                FlightCamera fc = FlightCamera.fetch;
                if (fc != null)
                {
                    if (fc.cameras != null && fc.cameras.Length > 0 && fc.cameras[0] != null)
                    {
                        return fc.cameras[0];
                    }

                    if (fc.mainCamera != null)
                    {
                        return fc.mainCamera;
                    }
                }
            }
            else if (scene == SceneKind.Map || scene == SceneKind.TrackingStation)
            {
                if (ScaledCamera.Instance != null && ScaledCamera.Instance.cam != null)
                {
                    return ScaledCamera.Instance.cam;
                }
            }
            else if (scene == SceneKind.Internal)
            {
                InternalCamera internalCam = InternalCamera.Instance;
                if (internalCam != null)
                {
                    Camera cam = internalCam.GetComponent<Camera>();
                    if (cam != null)
                    {
                        return cam;
                    }
                }
            }

            return Camera.main;
        }

        private static bool HasExpectedAntialiasing(Camera camera, object expectedMode)
        {
            if (camera == null || ppLayerType == null || ppLayerAaModeField == null || expectedMode == null)
            {
                return true;
            }

            Component layer = camera.GetComponent(ppLayerType);
            if (layer == null)
            {
                return false;
            }

            Behaviour behaviour = layer as Behaviour;
            if (behaviour != null && !behaviour.enabled)
            {
                return false;
            }

            object currentMode = ppLayerAaModeField.GetValue(layer);
            return Equals(currentMode, expectedMode);
        }

        private static void ResetLayerHistory(Camera camera)
        {
            if (camera == null || ppLayerType == null || ppLayerResetHistoryMethod == null)
            {
                return;
            }

            Component layer = camera.GetComponent(ppLayerType);
            if (layer != null)
            {
                ppLayerResetHistoryMethod.Invoke(layer, null);
            }
        }

        private static string DescribeCameraAa(Camera camera)
        {
            if (camera == null)
            {
                return "<null>";
            }

            Component layer = ppLayerType != null ? camera.GetComponent(ppLayerType) : null;
            if (layer == null)
            {
                return $"'{camera.name}'(no PostProcessLayer)";
            }

            object mode = ppLayerAaModeField != null ? ppLayerAaModeField.GetValue(layer) : null;
            Behaviour behaviour = layer as Behaviour;
            bool enabled = behaviour == null || behaviour.enabled;
            return $"'{camera.name}'(AA={mode}, enabled={enabled})";
        }

        private static object ToTufxSceneEnum(SceneKind scene)
        {
            switch (scene)
            {
                case SceneKind.MainMenu:
                    return sceneEnumMainMenu;
                case SceneKind.SpaceCenter:
                    return sceneEnumSpaceCenter;
                case SceneKind.Editor:
                    return sceneEnumEditor;
                case SceneKind.Flight:
                    return sceneEnumFlight;
                case SceneKind.Map:
                    return sceneEnumMap;
                case SceneKind.Internal:
                    return sceneEnumInternal;
                case SceneKind.TrackingStation:
                    return sceneEnumTrackingStation;
                default:
                    return null;
            }
        }

        private static bool EnsureReflectionInitialized()
        {
            if (reflectionInitialized)
            {
                return tufxAvailable;
            }

            reflectionInitialized = true;

            try
            {
                Assembly tufxAssembly = FindTufxAssembly();
                if (tufxAssembly == null)
                {
                    tufxAvailable = false;
                    return false;
                }

                loaderType = tufxAssembly.GetType("TUFX.TexturesUnlimitedFXLoader", false);
                settingsType = tufxAssembly.GetType("TUFX.TUFXGameSettings", false);
                sceneEnumType = tufxAssembly.GetType("TUFX.TUFXScene", false);
                profileType = tufxAssembly.GetType("TUFX.TUFXProfile", false);
                ppLayerType = tufxAssembly.GetType("UnityEngine.Rendering.PostProcessing.PostProcessLayer", false);
                aaEnumType = tufxAssembly.GetType("UnityEngine.Rendering.PostProcessing.PostProcessLayer+Antialiasing", false);

                if (loaderType == null || settingsType == null || sceneEnumType == null
                    || profileType == null || ppLayerType == null || aaEnumType == null)
                {
                    Debug.LogWarning($"{LogPrefix} TUFX assembly found, but expected types were missing. Save-sync disabled.");
                    tufxAvailable = false;
                    return false;
                }

                const BindingFlags AnyInstance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
                const BindingFlags AnyStatic = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

                loaderInstanceField = loaderType.GetField("INSTANCE", AnyStatic);
                loaderProfilesProp = loaderType.GetProperty("Profiles", AnyInstance);
                loaderCurrentProfileNameProp = loaderType.GetProperty("CurrentProfileName", AnyInstance);
                loaderApplyProfileMethod = loaderType.GetMethod("ApplyProfile", AnyInstance, null, new[] { profileType, sceneEnumType }, null);
                loaderApplyProfileToCameraMethod = loaderType.GetMethod(
                    "ApplyProfileToCamera",
                    AnyInstance,
                    null,
                    new[] { typeof(Camera), profileType, typeof(bool), typeof(bool) },
                    null);

                flightProfileField = settingsType.GetField("FlightSceneProfile", AnyInstance);
                ivaProfileField = settingsType.GetField("IVAProfile", AnyInstance);
                mapProfileField = settingsType.GetField("MapSceneProfile", AnyInstance);
                editorProfileField = settingsType.GetField("EditorSceneProfile", AnyInstance);
                kscProfileField = settingsType.GetField("SpaceCenterSceneProfile", AnyInstance);
                trackingProfileField = settingsType.GetField("TrackingStationProfile", AnyInstance);

                ppLayerAaModeField = ppLayerType.GetField("antialiasingMode", AnyInstance);
                ppLayerResetHistoryMethod = ppLayerType.GetMethod("ResetHistory", AnyInstance, null, Type.EmptyTypes, null);

                sceneEnumMainMenu = Enum.Parse(sceneEnumType, "MainMenu");
                sceneEnumSpaceCenter = Enum.Parse(sceneEnumType, "SpaceCenter");
                sceneEnumEditor = Enum.Parse(sceneEnumType, "Editor");
                sceneEnumFlight = Enum.Parse(sceneEnumType, "Flight");
                sceneEnumMap = Enum.Parse(sceneEnumType, "Map");
                sceneEnumInternal = Enum.Parse(sceneEnumType, "Internal");
                sceneEnumTrackingStation = Enum.Parse(sceneEnumType, "TrackingStation");

                aaEnumSmaa = Enum.Parse(aaEnumType, "SubpixelMorphologicalAntialiasing");
                aaEnumTaa = Enum.Parse(aaEnumType, "TemporalAntialiasing");

                if (loaderInstanceField == null
                    || loaderProfilesProp == null
                    || loaderCurrentProfileNameProp == null
                    || loaderApplyProfileMethod == null
                    || flightProfileField == null
                    || ivaProfileField == null
                    || mapProfileField == null
                    || editorProfileField == null
                    || kscProfileField == null
                    || trackingProfileField == null
                    || ppLayerAaModeField == null)
                {
                    Debug.LogWarning($"{LogPrefix} TUFX reflection binding incomplete. Save-sync disabled.");
                    tufxAvailable = false;
                    return false;
                }

                tufxAvailable = true;
                return true;
            }
            catch (Exception ex)
            {
                Debug.LogError($"{LogPrefix} Failed to bind TUFX reflection: {ex}");
                tufxAvailable = false;
                return false;
            }
        }

        private static Assembly FindTufxAssembly()
        {
            if (AssemblyLoader.loadedAssemblies != null)
            {
                for (int i = 0; i < AssemblyLoader.loadedAssemblies.Count; i++)
                {
                    Assembly asm = AssemblyLoader.loadedAssemblies[i].assembly;
                    if (asm != null && asm.GetType("TUFX.TexturesUnlimitedFXLoader", false) != null)
                    {
                        return asm;
                    }
                }
            }

            Assembly[] all = AppDomain.CurrentDomain.GetAssemblies();
            for (int i = 0; i < all.Length; i++)
            {
                if (all[i].GetType("TUFX.TexturesUnlimitedFXLoader", false) != null)
                {
                    return all[i];
                }
            }

            return null;
        }
    }
}

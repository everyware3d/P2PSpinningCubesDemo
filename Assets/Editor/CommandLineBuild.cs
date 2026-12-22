
using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Reflection;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEditor.PackageManager;
using UnityEditor.PackageManager.Requests;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEditor.Build.Profile;

public static class CommandLineBuild
{
    private const string ScenePath =
        "Assets/Scenes/P2PSpinningCubesDemo.unity";
    private const string MetaScenePath =
        "Assets/Scenes/MetaP2PSpinningCubesDemo.unity";
    private const string VisionScenePath =
        "Assets/Scenes/VisionProP2PSpinningCubesDemo.unity";
    private const string PendingBuildKey =
        "CommandLineBuild.PendingExport";

    // Tracks XR removal across the script/assembly reload caused by UPM.
    private const string PendingXRRemovalKey =
        "CommandLineBuild.PendingXRRemoval";

    // Only remove Meta-specific packages when building another platform.
    // Keep com.unity.xr.management: the visionOS XR plug-in needs it,
    // even when we're exporting a regular iOS/Android/macOS player.
    private static readonly string[] MetaXRPackageNames =
    {
        "com.meta.xr.sdk.all",
        "com.unity.xr.openxr"
    };

    private static double xrRemovalWaitStarted = -1;
    private const double XRRemovalTimeoutSeconds = 120;

    private const string OpenXRLoaderName =
        "UnityEngine.XR.OpenXR.OpenXRLoader";

    private const string VisionOSLoaderName =
        "UnityEngine.XR.VisionOS.VisionOSLoader";

    private enum ExportType
    {
        Android,
        Meta,
        IOS,
        OSX,
        Windows,
        Vision
    }

    // ---------------------------------------------------------
    // One-time Meta package installation
    // ---------------------------------------------------------

    // [MenuItem("Tools/P2P/3) Configure Meta XR")]
    public static void ConfigureMetaXR()
    {
        Debug.Log("Configuring Meta XR after package installation...");
        MetaXRConfiguration.ConfigureMetaXR();
    }

    public static void InstallPackage(string packageName, string packageDescription, Action afterInstallFunction = null)
    {
        var packages = new List<string>();

        if (!HasPackage(packageName))
            packages.Add(packageName);

        if (packages.Count == 0)
        {
            Debug.Log("The " + packageDescription + " is already installed.");
            if (Application.isBatchMode)
                EditorApplication.Exit(0);
            return;
        }

        Debug.Log("Installing: " + string.Join(", ", packages));

        AddAndRemoveRequest packageRequest = Client.AddAndRemove(
            packages.ToArray(),
            Array.Empty<string>());

        EditorApplication.CallbackFunction checkPackageFunction = null;
        checkPackageFunction = () =>
        {
            if (!packageRequest.IsCompleted)
                return;

            EditorApplication.update -= checkPackageFunction;

            CheckPackageInstallImpl(packageRequest, afterInstallFunction);
        };    
        EditorApplication.update += checkPackageFunction;
    }

    // [MenuItem("Tools/P2P/1) Install Meta XR Management")]
    public static void InstallXRManagement()
    {
        InstallPackage(
            "com.unity.xr.management",
            "Meta XR Management package");
    }

    // [MenuItem("Tools/P2P/2) Install OpenXR Package")]
    public static void InstallOpenXR()
    {
        InstallPackage(
            "com.unity.xr.openxr@1.19.0-pre.2",
            "OpenXR package");
    }

    // [MenuItem("Tools/P2P/4) Install Meta XR SDK Package")]
    public static void InstallMetaXRSDK()
    {
        InstallPackage(
            "com.meta.xr.sdk.all",
            "Meta XR All-in-One SDK package");
    }
    public static void InstallVisionOSXR()
    {
        InstallPackage(
            "com.unity.xr.visionos",
            "Apple visionOS XR Plugin");
    }
    public static void InstallPolySpatialVisionOS()
    {
        InstallPackage(
            "com.unity.polyspatial.visionos@3.1.5",
            "PolySpatial visionOS Plugin");
    }
    
    private static void CheckPackageInstallImpl(AddAndRemoveRequest pr, Action afterInstallAction = null)
    {
        if (pr == null ||
            !pr.IsCompleted)
            return;

        if (pr.Status == StatusCode.Success)
        {
            if (afterInstallAction != null)
            {
                afterInstallAction?.Invoke();
            }
            Debug.Log(
                "Meta package installation completed. " +
                "Reopen Unity if XR settings are not visible.");
        }
        else
        {
            Debug.LogError(
                "Package installation failed: " +
                pr.Error?.message +
                "\nIf the Meta package cannot be resolved, " +
                "install Meta XR All-in-One SDK from the Asset Store.");
        }
        if (Application.isBatchMode)
            EditorApplication.Exit(pr.Status == StatusCode.Success ? 0 : 1);
    }
    private static bool HasPackage(string packageName)
    {
        string name = packageName.Split('@')[0];

        return UnityEditor.PackageManager.PackageInfo
            .GetAllRegisteredPackages()
            .Any(p => p.name == name);

/*        return UnityEditor.PackageManager.PackageInfo
            .GetAllRegisteredPackages()
            .Any(p => p.name == packageName);*/
    }

    private static void VerifyMetaPackages()
    {
        string[] required =
        {
            "com.unity.xr.management",
            "com.unity.xr.openxr",
            "com.meta.xr.sdk.all"
        };

        foreach (string package in required)
        {
            if (!HasPackage(package))
            {
                throw new Exception(
                    $"Meta export requires package {package}. " +
                    "Run Tools/P2P/Install Meta Build Packages " +
                    "in the Unity Editor first.");
            }
        }
    }


    // Returns the packages that are actually present. The names passed
    // to AddAndRemove for removal must NOT include @version.
    private static string[] GetInstalledMetaXRPackages()
    {
        return MetaXRPackageNames.Where(HasPackage).ToArray();
    }

    // [MenuItem("Tools/P2P/5) Uninstall Meta XR")]
    public static void UnInstallMetaXR()
    {
        BeginMetaXRRemoval(null);
    }

    // If resumeExport is non-null, continue the requested non-Meta
    // export after Unity has completed uninstalling and reloading.
    private static void BeginMetaXRRemoval(ExportType? resumeExport)
    {
        string[] packagesToRemove = GetInstalledMetaXRPackages();

        if (packagesToRemove.Length == 0)
        {
            Debug.Log("No Meta XR packages to uninstall.");

            if (resumeExport.HasValue)
            {
                SessionState.EraseString(PendingXRRemovalKey);
                ExportType type = resumeExport.Value;
                EditorApplication.delayCall += () =>
                    ContinueWhenReady(GetBuildTarget(type), type);
            }
            else if (Application.isBatchMode)
            {
                EditorApplication.Exit(0);
            }
            return;
        }

        if (resumeExport.HasValue)
        {
            // Both keys survive an Editor assembly/domain reload.
            SessionState.SetString(PendingBuildKey,
                resumeExport.Value.ToString());
            SessionState.SetString(PendingXRRemovalKey, "1");
            xrRemovalWaitStarted = EditorApplication.timeSinceStartup;
        }

        Debug.Log("Uninstalling Meta XR before " +
            (resumeExport.HasValue ? resumeExport.Value.ToString() : "exit") +
            ": " + string.Join(", ", packagesToRemove));

        AddAndRemoveRequest request = Client.AddAndRemove(
            Array.Empty<string>(), packagesToRemove);

        EditorApplication.CallbackFunction checkFunction = null;
        checkFunction = () =>
        {
            if (!request.IsCompleted)
                return;

            EditorApplication.update -= checkFunction;

            if (request.Status != StatusCode.Success)
            {
                FailPendingExport("Meta XR uninstall failed: " +
                    request.Error?.message);
                return;
            }

            Debug.Log("Meta XR package removal request completed.");

            if (resumeExport.HasValue)
            {
                // Wait for package registration/import/compilation to
                // settle before the pending export resumes. If this
                // callback is lost during reload, InitializeOnLoadMethod
                // schedules the same continuation via SessionState.
                ExportType type = resumeExport.Value;
                EditorApplication.delayCall += () =>
                    ContinueWhenReady(GetBuildTarget(type), type);
            }
            else if (Application.isBatchMode)
            {
                EditorApplication.Exit(0);
            }
        };

        EditorApplication.update += checkFunction;
    }

    private static void FailPendingExport(string message)
    {
        SessionState.EraseString(PendingXRRemovalKey);
        SessionState.EraseString(PendingBuildKey);
        Debug.LogError(message);

        if (Application.isBatchMode)
            EditorApplication.Exit(1);
        else
            throw new Exception(message);
    }

    // ---------------------------------------------------------
    // Export entry points
    // ---------------------------------------------------------

    public static void ExportAndroid()
    {
        StartExport(
            BuildTargetGroup.Android,
            BuildTarget.Android,
            ExportType.Android);
    }

    public static void ExportMeta()
    {
        StartExport(
            BuildTargetGroup.Android,
            BuildTarget.Android,
            ExportType.Meta);
    }

    public static void ExportIOS()
    {
        StartExport(
            BuildTargetGroup.iOS,
            BuildTarget.iOS,
            ExportType.IOS);
    }

    public static void ExportOSX()
    {
        StartExport(
            BuildTargetGroup.Standalone,
            BuildTarget.StandaloneOSX,
            ExportType.OSX);
    }
    public static void ExportWindows()
    {
        StartExport(
            BuildTargetGroup.Standalone,
            BuildTarget.StandaloneWindows64,
            ExportType.Windows);
    }

    public static void ExportVision()
    {
        StartExport(
            BuildTargetGroup.VisionOS,
            BuildTarget.VisionOS,
            ExportType.Vision);
    }

    private static BuildTarget GetBuildTarget(ExportType type)
    {
        switch (type)
        {
            case ExportType.Android:
            case ExportType.Meta:
                return BuildTarget.Android;

            case ExportType.IOS:
                return BuildTarget.iOS;

            case ExportType.OSX:
                return BuildTarget.StandaloneOSX;

            case ExportType.Windows:
                return BuildTarget.StandaloneWindows64;

            case ExportType.Vision:
                return BuildTarget.VisionOS;

            default:
                throw new Exception(
                    $"Unsupported export type: {type}");
        }
    }

    // ---------------------------------------------------------
    // Platform switching
    // ---------------------------------------------------------

    private static void StartExport(
        BuildTargetGroup targetGroup,
        BuildTarget target,
        ExportType type)
    {
        Debug.Log($"Starting {type} export for {target}");

        // Non-Meta exports must run without Meta-specific packages.
        // Keep XR Plug-in Management installed for Apple visionOS.
        // Removal is asynchronous, so store the export request and
        // resume it when Unity is ready. Do not use -quit for these
        // entry points; RunExport() exits batch mode itself.
        if (type != ExportType.Meta)
        {
            string[] xrPackages = GetInstalledMetaXRPackages();
            if (xrPackages.Length > 0)
            {
                SessionState.SetString(PendingBuildKey, type.ToString());
                BeginMetaXRRemoval(type);
                return;
            }
        }

        if (EditorUserBuildSettings.activeBuildTarget == target)
        {
            SessionState.EraseString(PendingBuildKey);
            RunExport(type);
            return;
        }

        Debug.Log(
            $"Switching build target from " +
            $"{EditorUserBuildSettings.activeBuildTarget} to {target}");

        SessionState.SetString(PendingBuildKey, type.ToString());

        bool switched = EditorUserBuildSettings.SwitchActiveBuildTarget(
            targetGroup, target);

        if (!switched)
        {
            FailPendingExport($"Failed to switch build target to {target}.");
            return;
        }

        // Some target switches don't trigger a domain reload.
        EditorApplication.delayCall += () => ContinueWhenReady(target, type);
    }

    // Called following a domain reload, either from package removal
    // or from changing the active build target.
    [InitializeOnLoadMethod]
    private static void ContinuePendingBuild()
    {
        string pending = SessionState.GetString(PendingBuildKey, "");
        if (string.IsNullOrEmpty(pending))
            return;

        if (!Enum.TryParse(pending, out ExportType type))
        {
            FailPendingExport("Invalid pending export: " + pending);
            return;
        }

        EditorApplication.delayCall += () =>
            ContinueWhenReady(GetBuildTarget(type), type);
    }

    private static void ContinueWhenReady(BuildTarget target, ExportType type)
    {
        // A previously scheduled callback may still exist after the
        // export has started. Never run the same export twice.
        if (SessionState.GetString(PendingBuildKey, "") != type.ToString())
            return;

        if (EditorApplication.isCompiling || EditorApplication.isUpdating)
        {
            EditorApplication.delayCall += () => ContinueWhenReady(target, type);
            return;
        }

        if (type != ExportType.Meta)
        {
            string[] remaining = GetInstalledMetaXRPackages();
            if (remaining.Length > 0)
            {
                // A package-removal operation can reload the scripts,
                // invalidating its callback. Poll registered packages
                // instead of starting a second conflicting operation.
                if (SessionState.GetString(PendingXRRemovalKey, "") == "1")
                {
                    if (xrRemovalWaitStarted < 0)
                        xrRemovalWaitStarted = EditorApplication.timeSinceStartup;

                    if (EditorApplication.timeSinceStartup -
                        xrRemovalWaitStarted > XRRemovalTimeoutSeconds)
                    {
                        FailPendingExport(
                            "XR removal did not finish. Remaining packages: " +
                            string.Join(", ", remaining));
                        return;
                    }

                    EditorApplication.delayCall += () =>
                        ContinueWhenReady(target, type);
                    return;
                }

                // Covers restoration after a platform-switch reload.
                BeginMetaXRRemoval(type);
                return;
            }

            SessionState.EraseString(PendingXRRemovalKey);
            xrRemovalWaitStarted = -1;
        }

        if (EditorUserBuildSettings.activeBuildTarget != target)
        {
            Debug.Log($"Switching to {target} after XR cleanup.");

            bool switched = EditorUserBuildSettings.SwitchActiveBuildTarget(
                BuildPipeline.GetBuildTargetGroup(target),
                target);

            if (!switched)
            {
                FailPendingExport($"Failed to switch build target to {target}.");
                return;
            }

            EditorApplication.delayCall += () => ContinueWhenReady(target, type);
            return;
        }

        SessionState.EraseString(PendingBuildKey);
        Debug.Log($"Ready to export {type}; target={target}.");
        RunExport(type);
    }

    private static void RunExport(ExportType type)
    {
        try
        {
            PerformExport(type);

            // Non-Meta exports may have required asynchronous removal,
            // and therefore run without -quit in batch mode.
            if (type != ExportType.Meta && Application.isBatchMode)
                EditorApplication.Exit(0);
        }
        catch (Exception e)
        {
            Debug.LogException(e);
            if (type != ExportType.Meta && Application.isBatchMode)
                EditorApplication.Exit(1);
            else
                throw;
        }
    }

    // ---------------------------------------------------------
    // XR configuration
    //
    // Uses reflection so the script still compiles before
    // XR Plug-in Management has been installed.
    // ---------------------------------------------------------

    private static Type FindType(string fullName)
    {
        foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
        {
            Type type = assembly.GetType(fullName, false);
            if (type != null)
                return type;
        }

        return null;
    }

    // Apply XR Project Validation automatic fixes repeatedly, because one
    // fix can change which other rules are enabled or failing.
    // Reflection keeps non-XR builds free of a compile-time XR Core Utils dependency.
    public static void FixAllXRProjectValidation(BuildTargetGroup group)
    {
        const int maxPasses = 5;

        Type validatorType = FindType("Unity.XR.CoreUtils.Editor.BuildValidator");
        Type ruleType = FindType("Unity.XR.CoreUtils.Editor.BuildValidationRule");
        if (validatorType == null || ruleType == null)
            throw new Exception("XR Core Utilities validation types are unavailable.");

        const BindingFlags flags = BindingFlags.Public |
            BindingFlags.NonPublic | BindingFlags.Static;

        MethodInfo getIssues = validatorType.GetMethod(
            "GetCurrentValidationIssues", flags);
        if (getIssues == null)
            throw new Exception("XR GetCurrentValidationIssues API not found.");

        PropertyInfo fixItProperty = ruleType.GetProperty("FixIt");
        PropertyInfo automaticProperty = ruleType.GetProperty("FixItAutomatic");
        PropertyInfo messageProperty = ruleType.GetProperty("Message");
        PropertyInfo categoryProperty = ruleType.GetProperty("Category");
        PropertyInfo errorProperty = ruleType.GetProperty("Error");
        PropertyInfo fixMessageProperty = ruleType.GetProperty("FixItMessage");
        PropertyInfo helpTextProperty = ruleType.GetProperty("HelpText");
        if (fixItProperty == null || automaticProperty == null ||
            messageProperty == null || categoryProperty == null ||
            errorProperty == null)
            throw new Exception("XR BuildValidationRule API has changed.");

        Type failureSetType = typeof(HashSet<>).MakeGenericType(ruleType);

        List<object> ReadFailures()
        {
            object failures = Activator.CreateInstance(failureSetType);
            getIssues.Invoke(null, new object[] { failures, group });
            return ((System.Collections.IEnumerable)failures).Cast<object>().ToList();
        }

        string Describe(object rule)
        {
            string category = categoryProperty.GetValue(rule) as string;
            string message = messageProperty.GetValue(rule) as string;
            return string.IsNullOrEmpty(category)
                ? message ?? "(unnamed XR validation rule)"
                : $"[{category}] {message}";
        }

        List<object> remaining = ReadFailures();

        for (int pass = 1; pass <= maxPasses && remaining.Count > 0; pass++)
        {
            var automaticFixes = remaining.Where(rule =>
                fixItProperty.GetValue(rule) is Action &&
                (bool)automaticProperty.GetValue(rule)).ToList();

            Debug.Log($"[XR Validation] {group} pass {pass}/{maxPasses}: " +
                $"{remaining.Count} issues, {automaticFixes.Count} automatic fixes.");

            if (automaticFixes.Count == 0)
                break;

            // Compare exact rule objects, not just the number of failures.
            // A fix can clear one issue and uncover another.
            var before = new HashSet<object>(remaining);

            foreach (object rule in automaticFixes)
            {
                // Recheck before applying: an earlier fix may have
                // already resolved this rule or disabled it.
                if (!ReadFailures().Contains(rule))
                    continue;

                Debug.Log("[XR Validation] Fixing: " + Describe(rule));
                try
                {
                    // Invoke the same FixIt action as Unity's Fix All.
                    // Unlike BuildValidator.FixIssues, errors aren't swallowed.
                    ((Action)fixItProperty.GetValue(rule))();
                }
                catch (Exception ex)
                {
                    Debug.LogError("[XR Validation] Fix failed: " + Describe(rule));
                    Debug.LogException(ex);
                }
            }

            AssetDatabase.SaveAssets();
            EditorSceneManager.SaveOpenScenes();
            remaining = ReadFailures();

            Debug.Log($"[XR Validation] Remaining after pass {pass}: " +
                remaining.Count);

            if (before.SetEquals(remaining))
            {
                Debug.LogWarning(
                    "[XR Validation] No further progress; stopping retries.");
                break;
            }
        }

        int blockingErrors = 0;
        foreach (object rule in remaining)
        {
            bool isError = (bool)errorProperty.GetValue(rule);
            bool hasAutoFix = fixItProperty.GetValue(rule) is Action &&
                (bool)automaticProperty.GetValue(rule);
            string status = hasAutoFix
                ? "automatic fix did not resolve it"
                : "requires manual configuration";
            string details = fixMessageProperty?.GetValue(rule) as string;
            if (string.IsNullOrEmpty(details))
                details = helpTextProperty?.GetValue(rule) as string;

            string log = $"[XR Validation] Unresolved ({status}): " +
                Describe(rule) +
                (string.IsNullOrEmpty(details) ? "" : " | " + details);

            if (isError)
            {
                blockingErrors++;
                Debug.LogError(log);
            }
            else
            {
                Debug.LogWarning(log);
            }
        }

        if (blockingErrors > 0)
            throw new Exception($"XR validation for {group}: " +
                $"{blockingErrors} unresolved blocking error(s) " +
                $"among {remaining.Count} remaining issue(s).");

        Debug.Log($"[XR Validation] {group}: " +
            $"no blocking errors; {remaining.Count} warnings remaining.");
    }

    // Meta Quest: enable the Oculus Touch interaction profile explicitly.
    // This resolves both the OVRInput compatibility error and the generic
    // "at least one interaction profile" warning. Unlike the validation
    // Fix All button, this does not depend on FixItAutomatic.
    private static void ConfigureMetaOpenXRInteractionProfile()
    {
        Type settingsType = FindType(
            "UnityEngine.XR.OpenXR.OpenXRSettings");
        Type profileType = FindType(
            "UnityEngine.XR.OpenXR.Features.Interactions.OculusTouchControllerProfile");

        if (settingsType == null || profileType == null)
            throw new Exception(
                "OpenXR Settings or OculusTouchControllerProfile is unavailable. " +
                "Check that the OpenXR package has finished installing.");

        MethodInfo getSettings = settingsType.GetMethod(
            "GetSettingsForBuildTargetGroup",
            BindingFlags.Public | BindingFlags.Static,
            null, new[] { typeof(BuildTargetGroup) }, null);
        MethodInfo getFeature = settingsType.GetMethod(
            "GetFeature", new[] { typeof(Type) });

        if (getSettings == null || getFeature == null)
            throw new Exception("This OpenXR version has an unexpected Settings API.");

        Func<UnityEngine.Object> fetchSettings = () =>
            getSettings.Invoke(null, new object[] { BuildTargetGroup.Android })
                as UnityEngine.Object;

        UnityEngine.Object settings = fetchSettings();
        if (settings == null)
            throw new Exception("Android OpenXR settings are missing. " +
                "Open XR Plug-in Management once or repair the settings asset.");

        object feature = getFeature.Invoke(settings, new object[] { profileType });
        if (feature == null)
        {
            // Older/newly installed OpenXR packages can need a feature refresh.
            Type helpers = FindType("UnityEditor.XR.OpenXR.Features.FeatureHelpers");
            MethodInfo refresh = helpers?.GetMethod(
                "RefreshFeatures", BindingFlags.Public | BindingFlags.Static,
                null, new[] { typeof(BuildTargetGroup) }, null);
            if (refresh == null)
                throw new Exception("Oculus Touch profile is not registered and " +
                    "OpenXR FeatureHelpers.RefreshFeatures is unavailable.");

            refresh.Invoke(null, new object[] { BuildTargetGroup.Android });
            settings = fetchSettings();
            if (settings == null)
                throw new Exception("Android OpenXR settings disappeared after refresh.");
            feature = getFeature.Invoke(settings, new object[] { profileType });
        }

        if (!(feature is UnityEngine.Object featureAsset))
            throw new Exception("Oculus Touch profile feature is missing. " +
                "Inspect Assets/XR/Settings/OpenXR Package Settings.asset.");

        PropertyInfo enabled = feature.GetType().GetProperty(
            "enabled", BindingFlags.Public | BindingFlags.Instance);
        if (enabled == null || !enabled.CanWrite)
            throw new Exception("Oculus Touch feature.enabled is unavailable.");

        if (!(bool)enabled.GetValue(feature))
        {
            enabled.SetValue(feature, true);
            EditorUtility.SetDirty(featureAsset);
            EditorUtility.SetDirty(settings);
            AssetDatabase.SaveAssets();
            Debug.Log("[XR Meta] Enabled Oculus Touch Controller Profile (Android).");
        }
        else
        {
            Debug.Log("[XR Meta] Oculus Touch Controller Profile already enabled.");
        }

        // Verify after saving, instead of assuming the setting persisted.
        settings = fetchSettings();
        feature = getFeature.Invoke(settings, new object[] { profileType });
        if (feature == null || !(bool)enabled.GetValue(feature))
            throw new Exception("Oculus Touch profile did not remain enabled.");
    }

    // The Meta SDK adds a companion OpenXR proximity interaction feature.
    // Its project validation rule can have an individual Fix button without
    // being selected by Unity's "Fix All". Invoke that specific rule's FixIt
    // instead of depending on a Meta SDK type/namespace that changes by version.
    private static void FixMetaOculusTouchProximityInteraction()
    {
        Type validatorType = FindType("Unity.XR.CoreUtils.Editor.BuildValidator");
        Type ruleType = FindType("Unity.XR.CoreUtils.Editor.BuildValidationRule");
        if (validatorType == null || ruleType == null)
        {
            Debug.LogWarning("[XR Meta] Cannot check proximity interaction: " +
                "XR validation API is unavailable.");
            return;
        }

        const BindingFlags flags = BindingFlags.Public |
            BindingFlags.NonPublic | BindingFlags.Static;
        MethodInfo getIssues = validatorType.GetMethod(
            "GetCurrentValidationIssues", flags);
        PropertyInfo messageProperty = ruleType.GetProperty("Message");
        PropertyInfo fixItProperty = ruleType.GetProperty("FixIt");
        if (getIssues == null || messageProperty == null || fixItProperty == null)
            throw new Exception("XR validation rule API changed.");

        Type setType = typeof(HashSet<>).MakeGenericType(ruleType);

        List<object> ReadMatchingRules()
        {
            object failures = Activator.CreateInstance(setType);
            getIssues.Invoke(null, new object[] {
                failures, BuildTargetGroup.Android
            });
            return ((System.Collections.IEnumerable)failures)
                .Cast<object>()
                .Where(rule =>
                    (messageProperty.GetValue(rule) as string ?? "")
                        .IndexOf("Oculus Touch Controller Proximity Interaction",
                            StringComparison.OrdinalIgnoreCase) >= 0)
                .ToList();
        }

        List<object> rules = ReadMatchingRules();
        if (rules.Count == 0)
        {
            Debug.Log("[XR Meta] Oculus Touch proximity validation passed.");
            return;
        }

        foreach (object rule in rules)
        {
            if (!(fixItProperty.GetValue(rule) is Action fix))
            {
                Debug.LogWarning("[XR Meta] Proximity rule has no Fix action: " +
                    messageProperty.GetValue(rule));
                continue;
            }

            Debug.Log("[XR Meta] Applying individual proximity Fix: " +
                messageProperty.GetValue(rule));
            try
            {
                fix();
            }
            catch (Exception ex)
            {
                Debug.LogError("[XR Meta] Proximity Fix failed: " + ex.Message);
                Debug.LogException(ex);
            }
        }

        AssetDatabase.SaveAssets();

        // A rule may report Fix success even if the underlying feature did
        // not persist. The standard validator will log remaining warnings.
        if (ReadMatchingRules().Count > 0)
            Debug.LogWarning("[XR Meta] Proximity validation remains after Fix; " +
                "inspect Android OpenXR Features and the Editor log.");
        else
            Debug.Log("[XR Meta] Oculus Touch proximity validation resolved.");
    }

    // One-time maintenance method. Invoke separately from the export:
    //   Unity -batchmode -quit -projectPath ... \
    //       -executeMethod CommandLineBuild.RepairDuplicateMetaOpenXRSettings
    // This calls the same repair behind the individual "Fix" button, which
    // can be deliberately excluded from the generic Fix All action.
    // Do not run it on every build: regenerating OpenXR settings can reset
    // settings and can require a Unity domain reload.
    public static void RepairDuplicateMetaOpenXRSettings()
    {
        Type validatorType = FindType("Unity.XR.CoreUtils.Editor.BuildValidator");
        Type ruleType = FindType("Unity.XR.CoreUtils.Editor.BuildValidationRule");
        if (validatorType == null || ruleType == null)
            throw new Exception("XR Project Validation is not installed.");

        MethodInfo getIssues = validatorType.GetMethod(
            "GetCurrentValidationIssues", BindingFlags.Public |
            BindingFlags.NonPublic | BindingFlags.Static);
        if (getIssues == null)
            throw new Exception("XR GetCurrentValidationIssues was not found.");

        Type setType = typeof(HashSet<>).MakeGenericType(ruleType);
        object failures = Activator.CreateInstance(setType);
        getIssues.Invoke(null, new object[]
        {
            failures, BuildTargetGroup.Android
        });

        PropertyInfo message = ruleType.GetProperty("Message");
        PropertyInfo fixIt = ruleType.GetProperty("FixIt");
        if (message == null || fixIt == null)
            throw new Exception("XR validation rule API has changed.");

        object duplicateRule = ((System.Collections.IEnumerable)failures)
            .Cast<object>()
            .FirstOrDefault(rule =>
                (message.GetValue(rule) as string ?? "")
                .IndexOf("duplicate settings", StringComparison.OrdinalIgnoreCase) >= 0);

        if (duplicateRule == null)
        {
            Debug.Log("[XR Meta] No duplicate OpenXR settings issue found.");
            return;
        }

        if (!(fixIt.GetValue(duplicateRule) is Action repair))
            throw new Exception("The duplicate OpenXR settings rule has no " +
                "programmatic fix. Click its individual Fix button in Unity.");

        // Unity has had versions where regeneration removes customized
        // feature settings. Make an out-of-Assets backup before invoking it.
        string projectRoot = Directory.GetParent(Application.dataPath)!.FullName;
        string backupDirectory = Path.Combine(projectRoot, "Library",
            "XRValidationBackups", DateTime.UtcNow.ToString("yyyyMMdd-HHmmss") +
            "-" + Guid.NewGuid().ToString("N").Substring(0, 8));
        Directory.CreateDirectory(backupDirectory);

        string[] assets = AssetDatabase.FindAssets("OpenXR Package Settings")
            .Select(AssetDatabase.GUIDToAssetPath)
            .Where(path => path.EndsWith(".asset", StringComparison.OrdinalIgnoreCase) &&
                Path.GetFileName(path).StartsWith("OpenXR Package Settings",
                    StringComparison.OrdinalIgnoreCase))
            .Distinct().ToArray();

        if (assets.Length == 0)
            throw new Exception("Cannot locate the OpenXR Package Settings asset. " +
                "Refusing to regenerate without a backup.");

        foreach (string assetPath in assets)
        {
            string original = Path.Combine(projectRoot, assetPath);
            if (!File.Exists(original))
                throw new Exception("Cannot back up OpenXR asset: " + original);
            string destination = Path.Combine(backupDirectory,
                assetPath.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            File.Copy(original, destination, true);
            if (File.Exists(original + ".meta"))
                File.Copy(original + ".meta", destination + ".meta", true);
        }

        Debug.Log("[XR Meta] OpenXR settings backup: " + backupDirectory);
        Debug.Log("[XR Meta] Running Unity's duplicate-settings repair.");
        repair();
        AssetDatabase.SaveAssets();
        Debug.Log("[XR Meta] Repair requested. Restart Unity before " +
            "the next Meta export; that export will re-enable Oculus Touch.");
    }

    private static void ConfigureAndroidXR(bool meta)
    {
        if (!meta && !HasPackage("com.unity.xr.management"))
            return;

        if (meta)
            VerifyMetaPackages();

        Type perTargetType = FindType(
            "UnityEditor.XR.Management.XRGeneralSettingsPerBuildTarget");

        Type generalType = FindType(
            "UnityEngine.XR.Management.XRGeneralSettings");

        Type metadataType = FindType(
            "UnityEditor.XR.Management.Metadata.XRPackageMetadataStore");

        if (perTargetType == null ||
            generalType == null ||
            metadataType == null)
        {
            throw new Exception(
                "XR Management assemblies are not loaded. " +
                "Restart Unity after installing the XR packages.");
        }

        const BindingFlags staticFlags =
            BindingFlags.Public | BindingFlags.Static;

        const BindingFlags instanceFlags =
            BindingFlags.Public | BindingFlags.Instance;

        // Look up the XR settings container registered with
        // Unity's build settings.

        const string settingsKey =
            "com.unity.xr.management.loader_settings";

        UnityEngine.Object containerObject;

        bool found = EditorBuildSettings.TryGetConfigObject(
            settingsKey, out containerObject);

        if (!found || containerObject == null)
        {
            if (!meta)
                return;

            // First-time XR configuration: create the settings asset.
            if (!AssetDatabase.IsValidFolder("Assets/XR"))
                AssetDatabase.CreateFolder("Assets", "XR");

            containerObject =
                ScriptableObject.CreateInstance(perTargetType);

            AssetDatabase.CreateAsset(
                containerObject,
                "Assets/XR/XRGeneralSettingsPerBuildTarget.asset");

            EditorBuildSettings.AddConfigObject(
                settingsKey, containerObject, true);
        }

        if (!perTargetType.IsInstanceOfType(containerObject))
        {
            throw new Exception(
                "Unexpected XR settings container type.");
        }

        MethodInfo getSettings = perTargetType.GetMethod(
            "SettingsForBuildTarget", instanceFlags);

        object generalSettings = getSettings.Invoke(
            containerObject,
            new object[] { BuildTargetGroup.Android });

        if (generalSettings == null && meta)
        {
            perTargetType.GetMethod(
                "CreateDefaultSettingsForBuildTarget",
                instanceFlags).Invoke(
                    containerObject,
                    new object[] { BuildTargetGroup.Android });

            generalSettings = getSettings.Invoke(
                containerObject,
                new object[] { BuildTargetGroup.Android });
        }

        if (generalSettings == null)
            return;

        object manager = generalType.GetProperty(
            "Manager", instanceFlags).GetValue(generalSettings);

        if (manager == null && meta)
        {
            perTargetType.GetMethod(
                "CreateDefaultManagerSettingsForBuildTarget",
                instanceFlags).Invoke(
                    containerObject,
                    new object[] { BuildTargetGroup.Android });

            generalSettings = getSettings.Invoke(
                containerObject,
                new object[] { BuildTargetGroup.Android });

            manager = generalType.GetProperty(
                "Manager", instanceFlags).GetValue(generalSettings);
        }

        if (meta)
        {
            if (manager == null)
                throw new Exception(
                    "Unable to create Android XR Manager Settings.");

            // Enable OpenXR as the Android XR provider.

            bool assigned = (bool)metadataType.GetMethod(
                "IsLoaderAssigned", staticFlags).Invoke(
                    null,
                    new object[]
                    {
                        OpenXRLoaderName,
                        BuildTargetGroup.Android
                    });

            if (!assigned)
            {
                bool success = (bool)metadataType.GetMethod(
                    "AssignLoader", staticFlags).Invoke(
                        null,
                        new object[]
                        {
                            manager,
                            OpenXRLoaderName,
                            BuildTargetGroup.Android
                        });

                if (!success)
                    throw new Exception(
                        "Failed to enable OpenXR for Android.");
            }
        }

        // Set "Initialize XR on Startup" for Android.
        // Disable it for ordinary Android phone exports.

        var serialized = new SerializedObject(
            (UnityEngine.Object)generalSettings);

        SerializedProperty initOnStart =
            serialized.FindProperty("m_InitManagerOnStart");

        if (initOnStart == null)
            throw new Exception(
                "XR Initialize on Startup setting not found.");

        initOnStart.boolValue = meta;
        serialized.ApplyModifiedProperties();

        EditorUtility.SetDirty(
            (UnityEngine.Object)generalSettings);

        if (manager is UnityEngine.Object managerObject)
            EditorUtility.SetDirty(managerObject);

        EditorUtility.SetDirty(containerObject);

        AssetDatabase.SaveAssets();

        Debug.Log(
            $"Android XR configured. " +
            $"Initialize on startup: {meta}, " +
            $"OpenXR requested: {meta}");
    }

    // Configure the visionOS XR provider and select PolySpatial RealityKit
    // without a hard compile dependency on com.unity.xr.visionos or XR Management.
    public static void ConfigureVisionOSXR()
    {
        string[] requiredPackages =
        {
            "com.unity.xr.management",
            "com.unity.xr.visionos",
            "com.unity.polyspatial",
            "com.unity.polyspatial.xr",
            "com.unity.polyspatial.visionos"
        };

        foreach (string package in requiredPackages)
        {
            if (!HasPackage(package))
                throw new Exception(
                    $"Vision export requires {package}. " +
                    "Install the visionOS XR and PolySpatial packages first.");
        }

        Type perTargetType = FindType(
            "UnityEditor.XR.Management.XRGeneralSettingsPerBuildTarget");
        Type generalType = FindType(
            "UnityEngine.XR.Management.XRGeneralSettings");
        Type metadataType = FindType(
            "UnityEditor.XR.Management.Metadata.XRPackageMetadataStore");
        Type visionSettingsType = FindType(
            "UnityEditor.XR.VisionOS.VisionOSSettings");

        if (perTargetType == null || generalType == null ||
            metadataType == null || visionSettingsType == null)
            throw new Exception(
                "visionOS/XR Editor assemblies are not loaded. " +
                "Run package installation in a separate Unity invocation.");

        const BindingFlags instanceFlags =
            BindingFlags.Public | BindingFlags.Instance;
        const BindingFlags staticFlags =
            BindingFlags.Public | BindingFlags.Static;
        const string settingsKey =
            "com.unity.xr.management.loader_settings";

        UnityEngine.Object containerObject;
        if (!EditorBuildSettings.TryGetConfigObject(
                settingsKey, out containerObject) || containerObject == null)
        {
            if (!AssetDatabase.IsValidFolder("Assets/XR"))
                AssetDatabase.CreateFolder("Assets", "XR");

            string path = "Assets/XR/XRGeneralSettingsPerBuildTarget.asset";
            containerObject =
                AssetDatabase.LoadAssetAtPath<UnityEngine.Object>(path);

            if (containerObject == null)
            {
                containerObject =
                    ScriptableObject.CreateInstance(perTargetType);
                AssetDatabase.CreateAsset(containerObject, path);
            }

            EditorBuildSettings.AddConfigObject(
                settingsKey, containerObject, true);
        }

        if (!perTargetType.IsInstanceOfType(containerObject))
            throw new Exception("Unexpected XR settings container type.");

        BuildTargetGroup group = BuildTargetGroup.VisionOS;
        MethodInfo getSettings = perTargetType.GetMethod(
            "SettingsForBuildTarget", instanceFlags);
        MethodInfo createSettings = perTargetType.GetMethod(
            "CreateDefaultSettingsForBuildTarget", instanceFlags);
        MethodInfo createManager = perTargetType.GetMethod(
            "CreateDefaultManagerSettingsForBuildTarget", instanceFlags);
        PropertyInfo managerProperty = generalType.GetProperty(
            "Manager", instanceFlags);

        if (getSettings == null || createSettings == null ||
            createManager == null || managerProperty == null)
            throw new Exception("Unexpected XR Management API version.");

        object generalSettings = getSettings.Invoke(
            containerObject, new object[] { group });
        if (generalSettings == null)
        {
            createSettings.Invoke(containerObject, new object[] { group });
            generalSettings = getSettings.Invoke(
                containerObject, new object[] { group });
        }
        if (generalSettings == null)
            throw new Exception("Could not create visionOS XR settings.");

        object manager = managerProperty.GetValue(generalSettings);
        if (manager == null)
        {
            createManager.Invoke(containerObject, new object[] { group });
            generalSettings = getSettings.Invoke(
                containerObject, new object[] { group });
            manager = managerProperty.GetValue(generalSettings);
        }
        if (manager == null)
            throw new Exception("Could not create visionOS XR manager.");

        MethodInfo isLoaderAssigned = metadataType.GetMethod(
            "IsLoaderAssigned", staticFlags);
        MethodInfo assignLoader = metadataType.GetMethod(
            "AssignLoader", staticFlags);
        if (isLoaderAssigned == null || assignLoader == null)
            throw new Exception("XR loader configuration APIs not found.");

        object[] loaderQuery = { VisionOSLoaderName, group };
        bool assigned = (bool)isLoaderAssigned.Invoke(null, loaderQuery);
        if (!assigned)
        {
            bool success = (bool)assignLoader.Invoke(
                null, new object[] { manager, VisionOSLoaderName, group });
            if (!success)
                throw new Exception(
                    "Failed to enable Apple visionOS XR Plug-in Provider.");
        }

        // Match the 'Initialize XR on Startup' setting for this target.
        var serialized = new SerializedObject(
            (UnityEngine.Object)generalSettings);
        SerializedProperty initOnStart =
            serialized.FindProperty("m_InitManagerOnStart");
        if (initOnStart == null)
            throw new Exception("XR Initialize on Startup setting missing.");
        initOnStart.boolValue = true;
        serialized.ApplyModifiedProperties();

        // The provider checkbox is distinct from App Mode. PolySpatial
        // needs RealityKit, not the default Windowed or Metal mode.
        MethodInfo getVisionSettings = visionSettingsType.GetMethod(
            "GetOrCreateSettings", staticFlags);
        PropertyInfo appModeProperty = visionSettingsType.GetProperty(
            "appMode", instanceFlags);
        if (getVisionSettings == null || appModeProperty == null ||
            !appModeProperty.CanWrite)
            throw new Exception("visionOS App Mode API not found.");

        object visionSettings = getVisionSettings.Invoke(null, null);
        if (!(visionSettings is UnityEngine.Object visionSettingsObject))
            throw new Exception("Could not load visionOS settings.");

        object realityKitMode = Enum.Parse(
            appModeProperty.PropertyType, "RealityKit");
        appModeProperty.SetValue(visionSettings, realityKitMode);

        EditorUtility.SetDirty((UnityEngine.Object)generalSettings);
        if (manager is UnityEngine.Object managerObject)
            EditorUtility.SetDirty(managerObject);
        EditorUtility.SetDirty(visionSettingsObject);
        EditorUtility.SetDirty(containerObject);
        AssetDatabase.SaveAssets();

        if (!(bool)isLoaderAssigned.Invoke(null, loaderQuery))
            throw new Exception("Apple visionOS XR provider is not enabled.");
        if (!Equals(appModeProperty.GetValue(visionSettings), realityKitMode))
            throw new Exception("Failed to set RealityKit App Mode.");

        Debug.Log("visionOS XR configured: Apple visionOS provider, " +
                  "Initialize on Startup, RealityKit with PolySpatial.");
    }

    // ---------------------------------------------------------
    // Build/export
    // ---------------------------------------------------------

    // Ensure every export uses exactly one Scene in both the
    // active Build Profile scene list and the open Editor scene setup.
    private static void ConfigureExportScene(string scenePath)
    {
        if (AssetDatabase.LoadAssetAtPath<SceneAsset>(scenePath) == null)
            throw new Exception($"Scene not found: {scenePath}");

        ChangeScene(scenePath);

        // In Unity 6, EditorBuildSettings.scenes refers to the active
        // Build Profile's scene list (or the global list if not overridden).
        EditorBuildSettings.scenes = new[]
        {
            new EditorBuildSettingsScene(scenePath, true)
        };

        EditorBuildSettingsScene[] buildScenes = EditorBuildSettings.scenes;
        if (buildScenes.Length != 1 ||
            !buildScenes[0].enabled ||
            buildScenes[0].path != scenePath)
        {
            throw new Exception(
                $"Failed to set single build scene: {scenePath}");
        }

        // Editor scene activation is an Edit-mode operation.
        // Configure exactly one open, loaded, active scene through
        // EditorSceneManager rather than SceneManager.SetActiveScene().
        EditorSceneManager.RestoreSceneManagerSetup(new[]
        {
            new SceneSetup
            {
                path = scenePath,
                isLoaded = true,
                isActive = true
            }
        });

        SceneSetup[] openedScenes = EditorSceneManager.GetSceneManagerSetup();
        if (openedScenes.Length != 1 ||
            openedScenes[0].path != scenePath ||
            !openedScenes[0].isLoaded ||
            !openedScenes[0].isActive)
        {
            throw new Exception(
                $"Failed to set one active Editor scene: {scenePath}. " +
                $"Editor scene count: {openedScenes.Length}");
        }

        Debug.Log($"Scene list: 1 enabled scene ({scenePath})");
        Debug.Log($"Open/active Editor scene: {openedScenes[0].path}");
    }

    private static void PerformExport(ExportType type)
    {
        BuildTarget target = GetBuildTarget(type);

        string projectPath =
            Directory.GetParent(Application.dataPath)!.FullName;

        string outputDirectory;
        string scenePath = ScenePath;

        BuildOptions buildOptions = BuildOptions.None;

        switch (type)
        {
            case ExportType.Android:
                outputDirectory = "../P2PSpinningCubesDemoAndroid";
                EditorUserBuildSettings.exportAsGoogleAndroidProject = true;
                PlayerSettings.Android.applicationEntry = AndroidApplicationEntry.GameActivity;
                ConfigureAndroidXR(false);
                break;

            case ExportType.Meta:
                outputDirectory = "../P2PSpinningCubesDemoMeta";
                scenePath = MetaScenePath;
                EditorUserBuildSettings.exportAsGoogleAndroidProject = true;

                ConfigureAndroidXR(true);
                ConfigureMetaOpenXRInteractionProfile();
                FixMetaOculusTouchProximityInteraction();

                // Standard Quest Android requirements.
                PlayerSettings.SetScriptingBackend(
                    UnityEditor.Build.NamedBuildTarget.Android,
                    ScriptingImplementation.IL2CPP);

                PlayerSettings.Android.targetArchitectures =
                    AndroidArchitecture.ARM64;

                break;

            case ExportType.IOS:
                outputDirectory = "P2PSpinningCubesDemoIOS";

                CanAppendBuild canAppend =
                    BuildPipeline.BuildCanBeAppended(
                        target,
                        Path.Combine(projectPath, outputDirectory));

                if (canAppend == CanAppendBuild.Yes)
                {
                    buildOptions |=
                        BuildOptions.AcceptExternalModificationsToPlayer;
                }
                break;

            case ExportType.OSX:
                outputDirectory = "P2PSpinningCubesDemoOSX";
                break;

            case ExportType.Windows:
                outputDirectory = "../P2PSpinningCubesDemoWindows";
                break;

            case ExportType.Vision:
                outputDirectory = "P2PSpinningCubesDemoVision";
                scenePath = VisionScenePath;
                ConfigureVisionOSXR();

                PlayerSettings.SetScriptingBackend(
                    UnityEditor.Build.NamedBuildTarget.VisionOS,
                    ScriptingImplementation.IL2CPP);

                CanAppendBuild visionCanAppend =
                    BuildPipeline.BuildCanBeAppended(
                        target,
                        Path.Combine(projectPath, outputDirectory));
                if (visionCanAppend == CanAppendBuild.Yes)
                {
                    buildOptions |=
                        BuildOptions.AcceptExternalModificationsToPlayer;
                }
                break;

            default:
                throw new Exception(
                    $"Unsupported export type: {type}");
        }

        string outputPath =
            Path.GetFullPath(
                Path.Combine(projectPath, outputDirectory));

        // Standalone Windows builds require a .exe file path, unlike
        // the directory-based iOS/Android exports.
        if (type == ExportType.Windows)
        {
            Directory.CreateDirectory(outputPath);
            outputPath = Path.Combine(outputPath, "P2PSpinningCubesDemo.exe");
        }

        Debug.Log($"Exporting {type} to: {outputPath}");
        Debug.Log($"Scene: {scenePath}");

        // Make the Editor scene list, the open scene, and the active
        // scene agree before compiling the Player for every platform.
        ConfigureExportScene(scenePath);

        if (type == ExportType.Meta || type == ExportType.Vision)
        {
            FixAllXRProjectValidation(
                type == ExportType.Meta
                    ? BuildTargetGroup.Android
                    : BuildTargetGroup.VisionOS);
        }

        BuildPlayerOptions options = new BuildPlayerOptions
        {
            // Also explicitly enforce the single scene in the Player build.
            scenes = new[] { scenePath },
            locationPathName = outputPath,
            target = target,
            options = buildOptions
        };



        options.options |= BuildOptions.DetailedBuildReport;
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        BuildReport report = BuildPipeline.BuildPlayer(options);
        stopwatch.Stop();
        Debug.Log(
            $"BuildPlayer total: {stopwatch.Elapsed.TotalSeconds:F1} seconds");
        Debug.Log(
            $"BuildReport total: {report.summary.totalTime.TotalSeconds:F1} seconds");
        foreach (var step in report.steps
            .OrderByDescending(s => s.duration)
            .Take(20))
        {
            Debug.Log(
                $"BUILD STEP: {step.name}: " +
                $"{step.duration.TotalSeconds:F1} seconds");
        }



        if (report.summary.result != BuildResult.Succeeded ||
            report.summary.totalErrors > 0)
        {
            throw new Exception(
                $"{type} export failed. " +
                $"Result: {report.summary.result}, " +
                $"Warnings: {report.summary.totalWarnings}, " +
                $"Errors: {report.summary.totalErrors}");
        }

        if (type == ExportType.Meta)
            FixMetaOpenXRPackaging(outputPath);

        Debug.Log(
            $"{type} export finished successfully. " +
            $"Warnings: {report.summary.totalWarnings}, " +
            $"Errors: {report.summary.totalErrors}");
    }

    private static void FixMetaOpenXRPackaging(string outputPath)
    {
        string gradlePath = Path.Combine(
            outputPath, "launcher", "build.gradle");

        if (!File.Exists(gradlePath))
            throw new Exception(
                "Meta launcher Gradle file not found: " + gradlePath);

        string contents = File.ReadAllText(gradlePath);

        const string rule =
            "pickFirsts += ['**/libopenxr_loader.so']";

        if (contents.Contains(rule))
            return;

        // Gradle allows multiple android { } blocks.
        string addition = @"

    android {
        packaging {
            jniLibs {
                pickFirsts += ['**/libopenxr_loader.so']
            }
        }
    }
    ";

        File.AppendAllText(gradlePath, addition);

        Debug.Log("Added Meta OpenXR packaging fix: " + gradlePath);
    }
    private const string TMPSettingsPath =
        "Assets/TextMesh Pro/Resources/TMP Settings.asset";

    public static void ImportTextMeshProEssentials()
    {
        if (AssetDatabase.LoadAssetAtPath<UnityEngine.Object>(
            TMPSettingsPath) != null)
        {
            Debug.Log("TMP Essentials already imported.");
            if (Application.isBatchMode)
                EditorApplication.Exit(0);
            return;
        }

        var package = UnityEditor.PackageManager.PackageInfo
            .GetAllRegisteredPackages()
            .FirstOrDefault(p => p.name == "com.unity.ugui");

        if (package == null)
            throw new Exception("Unity UI package is not installed.");

        string path = Path.Combine(
            package.resolvedPath,
            "Package Resources",
            "TMP Essential Resources.unitypackage");

        if (!File.Exists(path))
            throw new Exception("TMP Essentials not found: " + path);

        AssetDatabase.importPackageCompleted += OnTMPImportCompleted;
        AssetDatabase.importPackageFailed += OnTMPImportFailed;

        EditorApplication.delayCall += () =>
        {
            Debug.Log("Importing TMP Essentials from: " + path);
            AssetDatabase.ImportPackage(path, false);
        };
    }
    public static void UseNewInputSystem()
    {
        PlayerSettings settings =
            BuildProfile.GetActiveComponent<PlayerSettings>();

        if (settings == null)
            throw new Exception("PlayerSettings not found.");

        var serialized = new SerializedObject(settings);
        var property = serialized.FindProperty("activeInputHandler");

        if (property == null)
            throw new Exception("activeInputHandler not found.");

        // 0 = Input Manager (Old)
        // 1 = Input System Package (New)
        // 2 = Both

        if (property.intValue == 1)
        {
            Debug.Log("Input System Package (New) already enabled.");
            return;
        }

        Debug.Log($"Changing Active Input Handling: {property.intValue} -> 1");

        property.intValue = 1;
        serialized.ApplyModifiedProperties();

        EditorUtility.SetDirty(settings);
        AssetDatabase.SaveAssets();

        Debug.Log("Active Input Handling set to Input System Package (New).");
    }

    private static void OnTMPImportCompleted(string packageName)
    {
        if (packageName != "TMP Essential Resources")
            return;

        AssetDatabase.importPackageCompleted -= OnTMPImportCompleted;
        AssetDatabase.importPackageFailed -= OnTMPImportFailed;

        EditorApplication.delayCall += () =>
        {
            if (AssetDatabase.LoadAssetAtPath<UnityEngine.Object>(
                TMPSettingsPath) == null)
            {
                Debug.LogError("TMP Settings.asset missing after import.");
                if (Application.isBatchMode)
                    EditorApplication.Exit(1);
                return;
            }

            Debug.Log("TMP Essentials imported successfully.");

            if (Application.isBatchMode)
                EditorApplication.Exit(0);
        };
    }

    private static void OnTMPImportFailed(
        string packageName, string errorMessage)
    {
        if (packageName != "TMP Essential Resources")
            return;

        AssetDatabase.importPackageCompleted -= OnTMPImportCompleted;
        AssetDatabase.importPackageFailed -= OnTMPImportFailed;

        Debug.LogError("TMP Essentials import failed: " + errorMessage);

        if (Application.isBatchMode)
            EditorApplication.Exit(1);
    }

    public static void ChangeScene(string scenePath)
    {
        try
        {
            if (AssetDatabase.LoadAssetAtPath<SceneAsset>(scenePath) == null)
                throw new System.Exception("Scene not found: " + scenePath);

            var scene = EditorSceneManager.OpenScene(
                scenePath, OpenSceneMode.Single);

            if (!scene.IsValid() || !scene.isLoaded ||
                SceneManager.GetActiveScene().path != scenePath)
            {
                throw new System.Exception(
                    "Failed to activate scene: " + scenePath);
            }

            Debug.Log("Changed active scene to: " + scenePath);

            if (Application.isBatchMode)
            {
                EditorApplication.delayCall += () =>
                    EditorApplication.Exit(0);
            }
        }
        catch (System.Exception e)
        {
            Debug.LogException(e);

            if (Application.isBatchMode)
            {
                EditorApplication.delayCall += () =>
                    EditorApplication.Exit(1);
            }
            else
            {
                throw;
            }
        }
    }
    public static bool ChangeBuildTarget(BuildTarget target)
    {
        if (EditorUserBuildSettings.activeBuildTarget == target)
        {
            Debug.Log($"Build target already set to {target}");
            return true;
        }

        if (Application.isBatchMode)
        {
            throw new InvalidOperationException(
                $"Cannot switch to {target} during batchmode. " +
                "Use the Unity -buildTarget command-line argument.");
        }

        BuildTargetGroup group =
            BuildPipeline.GetBuildTargetGroup(target);

        Debug.Log($"Switching build target to {target}");

        bool success =
            EditorUserBuildSettings.SwitchActiveBuildTarget(
                group, target);

        if (!success)
            Debug.LogError($"Failed to switch build target to {target}");

        return success;
    }

    public static void ChangeToAndroid()
    {
        ChangeBuildTarget(BuildTarget.Android);
    }

    public static void ChangeToIOS()
    {
        ChangeBuildTarget(BuildTarget.iOS);
    }

    public static void ChangeToOSX()
    {
        ChangeBuildTarget(BuildTarget.StandaloneOSX);
    }
    public static void ChangeToWindows()
    {
        ChangeBuildTarget(BuildTarget.StandaloneWindows64);
    }

    public static void ChangeToVision()
    {
        ChangeBuildTarget(BuildTarget.VisionOS);
    }
    public static void ResetScene()
    {
        ChangeScene(ScenePath);
    }
    public static void ResetToMetaScene()
    {
        ChangeScene(MetaScenePath);
    }
    public static void ResetToVisionScene()
    {
        ChangeScene(VisionScenePath);
    }
    public static void ResetSceneAndBuildTargetToOSX()
    {
        ChangeToOSX();
        ResetScene();
    }
    public static void ResetSceneAndBuildTargetToWindows()
    {
        ChangeToWindows();
        ResetScene();
    }
}

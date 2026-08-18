using System.Collections.ObjectModel;
using System.IO;
using System.Reflection;
using System.Runtime.Loader;
using VisionForge.Contracts;

namespace VisionForge.Vision;

/// <summary>
/// 视觉检测处理器注册表：统一管理内置与插件检测流程。
/// 通过 AssemblyLoadContext 扫描 Plugins 目录，在运行时发现并加载
/// 实现了 <see cref="IVisionProcessor"/> 的程序集，实现"打包后放 DLL 即可扩展"。
/// 单个插件加载失败不会影响其他插件或主程序。
/// </summary>
public sealed class VisionProcessorRegistry
{
    // 已加载程序集路径集合，避免重复加载同一文件
    private readonly HashSet<string> loadedAssemblyPaths = new(StringComparer.OrdinalIgnoreCase);

    // 已登记的插件目录集合：用于解析插件的"私有依赖"（如 ZXing.Net）。
    // 当默认加载上下文在主程序基目录找不到某依赖时，从这些目录回退加载，
    // 从而支持插件携带第三方托管库（依赖不会被放进主程序基目录）。
    private static readonly HashSet<string> pluginDirectories = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// 注册默认加载上下文的 Resolving 回退：主程序基目录找不到时，从已登记
    /// 的 Plugins 目录解析插件私有依赖。静态构造保证事件只挂一次。
    /// </summary>
    static VisionProcessorRegistry()
    {
        AssemblyLoadContext.Default.Resolving += (context, name) =>
        {
            foreach (var dir in pluginDirectories)
            {
                var candidate = Path.Combine(dir, name.Name + ".dll");
                if (File.Exists(candidate))
                {
                    try { return context.LoadFromAssemblyPath(candidate); }
                    catch { /* 尝试下一个目录 */ }
                }
            }
            return null;
        };
    }

    /// <summary>当前可用的检测流程集合（绑定到主界面下拉框）。</summary>
    public ObservableCollection<IVisionProcessor> Processors { get; } = new();

    /// <summary>注册内置（随主程序编译）的检测流程，按 Name 去重。</summary>
    public void RegisterBuiltIn(IVisionProcessor processor)
    {
        Register(processor);
    }

    /// <summary>
    /// 扫描插件目录，加载其中实现了 <see cref="IVisionProcessor"/> 的类型。
    /// 目录不存在时安全返回。重复扫描同一 DLL 会被跳过（默认加载上下文不可卸载，
    /// 因此"替换已加载插件"需重启软件；"新增插件"可免重启，点重新扫描即可）。
    /// </summary>
    public PluginScanResult Scan(string pluginsDirectory, Func<IVisionProcessor, Exception?>? initialize = null)
    {
        pluginDirectories.Add(pluginsDirectory); // 登记目录，供 Resolving 回退解析插件私有依赖
        var added = new List<IVisionProcessor>();
        var failures = new List<string>();
        if (!Directory.Exists(pluginsDirectory)) return new PluginScanResult(added, failures);

        foreach (string dll in Directory.EnumerateFiles(pluginsDirectory, "*.dll"))
        {
            if (loadedAssemblyPaths.Contains(dll)) continue;

            try
            {
                // 加载到默认加载上下文；其依赖（如 Contracts、OpenCvSharp、插件私有库）
                // 会从主程序基目录或已登记的 Plugins 目录解析，从而保证契约类型与主程序是同一份。
                Assembly assembly = AssemblyLoadContext.Default.LoadFromAssemblyPath(dll);

                foreach (Type type in assembly.GetTypes())
                {
                    if (type.IsAbstract || type.IsInterface) continue;
                    if (!typeof(IVisionProcessor).IsAssignableFrom(type)) continue;
                    if (type.GetConstructor(Type.EmptyTypes) is null) continue; // 需要无参构造函数

                    try
                    {
                        var instance = (IVisionProcessor)Activator.CreateInstance(type)!;
                        ProcessorContractValidator.Validate(
                            instance.Key, instance.Name, instance.ResultColumns,
                            instance.RecipeFields, Processors.Select(x => x.Key));
                        Exception? initializationError = initialize?.Invoke(instance);
                        if (initializationError is not null) throw initializationError;
                        AddValidated(instance);
                        added.Add(instance);
                    }
                    catch (Exception ex)
                    {
                        // 单个插件实例化失败不应影响其他插件
                        failures.Add($"{Path.GetFileName(dll)} -> {type.FullName}: {ex.Message}");
                    }
                }
                if (added.Any(x => x.GetType().Assembly == assembly)) loadedAssemblyPaths.Add(dll);
            }
            catch (Exception ex)
            {
                failures.Add($"{Path.GetFileName(dll)}: {ex.Message}");
            }
        }
        return new PluginScanResult(added, failures);
    }

    private void Register(IVisionProcessor processor)
    {
        ArgumentNullException.ThrowIfNull(processor);
        ProcessorContractValidator.Validate(
            processor.Key, processor.Name, processor.ResultColumns,
            processor.RecipeFields, Processors.Select(x => x.Key));
        if (Processors.Any(x => string.Equals(x.Name, processor.Name, StringComparison.OrdinalIgnoreCase)))
            throw new ArgumentException($"处理器 Name 已存在：{processor.Name}");
        AddValidated(processor);
    }

    private void AddValidated(IVisionProcessor processor) => Processors.Add(processor);
}

public sealed record PluginScanResult(IReadOnlyList<IVisionProcessor> AddedProcessors, IReadOnlyList<string> Failures);

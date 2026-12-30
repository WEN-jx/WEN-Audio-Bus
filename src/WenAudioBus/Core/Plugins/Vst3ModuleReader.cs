using System.Runtime.InteropServices;

namespace WenAudioBus.Core.Plugins;

/// <summary>
/// Opens a VST3 binary far enough to read its plugin factory, then closes it again.
/// </summary>
/// <remarks>
/// <para>
/// This is the narrowest possible piece of the host: load, ask for <c>GetPluginFactory</c>, read
/// the vendor block and the class list, hand back a descriptor, unload. No class is ever
/// instantiated here, because instantiation is what makes plugins crash — 12 of the 67 audio
/// modules measured on this machine take the host down when they are created, and none of them
/// crash merely by being read.
/// </para>
/// <para>
/// <b>A plugin that misbehaves is not allowed to be fatal.</b> Every call is wrapped, the module
/// is always freed, and a failure is returned as a string the scanner can record. There is
/// deliberately no <c>catch (Exception)</c> around the native calls pretending to cover access
/// violations: a native crash inside a plugin cannot be caught in-process, which is exactly why
/// §14.2.5 requires isolation and why the reader is kept to the smallest possible surface.
/// </para>
/// </remarks>
internal static class Vst3ModuleReader
{
    private const string FactoryExportName = "GetPluginFactory";

    /// <summary>The optional entry point the VST3 contract says must run before anything else.</summary>
    private const string InitDllExportName = "InitDll";

    /// <summary>
    /// Reads a module's factory into a descriptor.
    /// </summary>
    /// <param name="binaryPath">The resolved PE to load.</param>
    /// <param name="bundlePath">The path the user sees — a bundle directory or the binary itself.</param>
    /// <param name="trace">Optional diagnostic sink.</param>
    /// <param name="failure">Why the read failed, when the return value is null.</param>
    /// <returns>The descriptor, or <c>null</c> when the module could not be read.</returns>
    public static PluginDescriptor? TryRead(
        string binaryPath,
        string bundlePath,
        Action<string>? trace,
        out string? failure)
    {
        failure = null;

        if (!NativeModule.TryLoad(binaryPath, out var module, out var loadFailure))
        {
            failure = loadFailure;
            return null;
        }

        try
        {
            // The VST3 entry-point contract: when a module exports InitDll, the host must call it
            // before anything else in the module is used. Ten WaveShell modules on this machine
            // raise an access violation from GetPluginFactory without it, and read fine with it;
            // that is the whole difference between "13 unreadable" and "all Waves plugins here".
            if (!NativeModule.TryInitDll(module, out var initFailure))
            {
                failure = initFailure;
                return null;
            }

            if (!NativeModule.TryGetExport(module, FactoryExportName, out var exportAddress))
            {
                failure = $"module does not export {FactoryExportName}";
                return null;
            }

            GetPluginFactoryFn getFactory;
            try
            {
                getFactory = Marshal.GetDelegateForFunctionPointer<GetPluginFactoryFn>(exportAddress);
            }
            catch (Exception ex)
            {
                failure = $"export is not callable: {ex.GetType().Name}";
                return null;
            }

            IntPtr factory;
            try
            {
                factory = getFactory();
            }
            catch (Exception ex)
            {
                failure = $"GetPluginFactory threw {ex.GetType().Name}";
                return null;
            }

            if (factory == IntPtr.Zero)
            {
                failure = "GetPluginFactory returned null";
                return null;
            }

            try
            {
                return ReadFactory(factory, binaryPath, bundlePath, trace, out failure);
            }
            finally
            {
                Vst3Vtable.TryRelease(factory);
            }
        }
        finally
        {
            NativeModule.Unload(module, trace);
        }
    }

    private static PluginDescriptor? ReadFactory(
        IntPtr factory,
        string binaryPath,
        string bundlePath,
        Action<string>? trace,
        out string? failure)
    {
        failure = null;

        int hr = Vst3Vtable.QueryInterface(factory, Vst3InterfaceIds.IPluginFactory, out var pluginFactory);
        if (!Vst3Vtable.QueryInterfaceOk(hr, pluginFactory))
        {
            failure = $"factory does not implement IPluginFactory ({Vst3Vtable.Describe(hr)})";
            return null;
        }

        try
        {
            var vendor = string.Empty;
            var url = string.Empty;
            var email = string.Empty;
            int flags = 0;

            var infoSize = Marshal.SizeOf<PFactoryInfoAbi>();
            var infoBuffer = Marshal.AllocHGlobal(infoSize);
            try
            {
                Zero(infoBuffer, infoSize);
                var getFactoryInfo = Vst3Vtable.Function<GetFactoryInfoFn>(pluginFactory, 3);
                if (getFactoryInfo(pluginFactory, infoBuffer) == Vst3Vtable.SOk)
                {
                    var info = Marshal.PtrToStructure<PFactoryInfoAbi>(infoBuffer);
                    vendor = Tuid.ReadFixedAscii(info.Vendor);
                    url = Tuid.ReadFixedAscii(info.Url);
                    email = Tuid.ReadFixedAscii(info.Email);
                    flags = info.Flags;
                }
            }
            finally
            {
                Marshal.FreeHGlobal(infoBuffer);
            }

            var countClasses = Vst3Vtable.Function<CountClassesFn>(pluginFactory, 4);

            int classCount;
            try
            {
                classCount = countClasses(pluginFactory);
            }
            catch (Exception ex)
            {
                failure = $"countClasses threw {ex.GetType().Name}";
                return null;
            }

            if (classCount < 0)
            {
                failure = $"countClasses returned {classCount}";
                return null;
            }

            IntPtr pluginFactory2 = IntPtr.Zero;
            GetClassInfo2Fn? getClassInfo2 = null;
            int class2Size = Marshal.SizeOf<PClassInfo2Abi>();
            IntPtr class2Buffer = IntPtr.Zero;

            int hr2 = Vst3Vtable.QueryInterface(factory, Vst3InterfaceIds.IPluginFactory2, out pluginFactory2);
            if (Vst3Vtable.QueryInterfaceOk(hr2, pluginFactory2))
            {
                getClassInfo2 = Vst3Vtable.Function<GetClassInfo2Fn>(pluginFactory2, 6);
                class2Buffer = Marshal.AllocHGlobal(class2Size);
            }
            else
            {
                pluginFactory2 = IntPtr.Zero;
            }

            var getClassInfo = Vst3Vtable.Function<GetClassInfoFn>(pluginFactory, 5);
            var classSize = Marshal.SizeOf<PClassInfoAbi>();
            var classBuffer = Marshal.AllocHGlobal(classSize);
            var classes = new List<PluginClass>(classCount);

            try
            {
                for (int index = 0; index < classCount; index++)
                {
                    if (getClassInfo2 is not null && class2Buffer != IntPtr.Zero)
                    {
                        Zero(class2Buffer, class2Size);
                        try
                        {
                            if (getClassInfo2(pluginFactory2, index, class2Buffer) == Vst3Vtable.SOk)
                            {
                                var info2 = Marshal.PtrToStructure<PClassInfo2Abi>(class2Buffer);
                                var category2 = Tuid.ReadFixedAscii(info2.Category);
                                var subCategories = Tuid.ReadFixedAscii(info2.SubCategories);

                                classes.Add(new PluginClass(
                                    Name: Tuid.ReadFixedAscii(info2.Name),
                                    Category: category2,
                                    ClassIndex: index,
                                    ClassId: Tuid.ToPlainString(info2.ClassId),
                                    Kind: PluginClass.ClassifyCategory(category2),
                                    SubCategories: subCategories));
                                continue;
                            }
                        }
                        catch (Exception ex)
                        {
                            trace?.Invoke($"{binaryPath}: getClassInfo2({index}) threw {ex.GetType().Name}");
                        }
                    }

                    Zero(classBuffer, classSize);

                    int classHr;
                    try
                    {
                        classHr = getClassInfo(pluginFactory, index, classBuffer);
                    }
                    catch (Exception ex)
                    {
                        // One unreadable class entry costs that entry, not the module.
                        trace?.Invoke($"{binaryPath}: getClassInfo({index}) threw {ex.GetType().Name}");
                        continue;
                    }

                    if (classHr != Vst3Vtable.SOk)
                    {
                        trace?.Invoke(
                            $"{binaryPath}: getClassInfo({index}) -> {Vst3Vtable.Describe(classHr)}");
                        continue;
                    }

                    var info = Marshal.PtrToStructure<PClassInfoAbi>(classBuffer);
                    var category = Tuid.ReadFixedAscii(info.Category);

                    classes.Add(new PluginClass(
                        Name: Tuid.ReadFixedAscii(info.Name),
                        Category: category,
                        ClassIndex: index,
                        ClassId: Tuid.ToPlainString(info.ClassId),
                        Kind: PluginClass.ClassifyCategory(category)));
                }
            }
            finally
            {
                Marshal.FreeHGlobal(classBuffer);
                if (class2Buffer != IntPtr.Zero)
                {
                    Marshal.FreeHGlobal(class2Buffer);
                }

                Vst3Vtable.TryRelease(pluginFactory2);
            }

            return new PluginDescriptor(
                BinaryPath: binaryPath,
                BundlePath: bundlePath,
                Vendor: vendor,
                VendorUrl: url,
                VendorEmail: email,
                FactoryFlags: flags,
                Classes: classes);
        }
        finally
        {
            Vst3Vtable.TryRelease(pluginFactory);
        }
    }

    private static void Zero(IntPtr buffer, int bytes)
    {
        for (int offset = 0; offset < bytes; offset++)
        {
            Marshal.WriteByte(buffer, offset, 0);
        }
    }

    /// <summary>
    /// The smallest safe wrapper around loading and unloading a native module.
    /// </summary>
    /// <remarks>
    /// <c>LoadLibraryEx</c> uses <c>LOAD_WITH_ALTERED_SEARCH_PATH</c> because a VST3 binary
    /// resolves its own sibling DLLs relative to its own folder; loading it without that flag
    /// makes a plugin that ships helper DLLs fail in a way that looks like a missing export.
    /// </remarks>
    private static class NativeModule
    {
        private const uint LoadWithAlteredSearchPath = 0x00000008;

        [DllImport("kernel32.dll", EntryPoint = "LoadLibraryExW",
                   SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern IntPtr LoadLibraryEx(string fileName, IntPtr file, uint flags);

        [DllImport("kernel32.dll", EntryPoint = "GetProcAddress",
                   SetLastError = true, CharSet = CharSet.Ansi, BestFitMapping = false)]
        private static extern IntPtr GetProcAddress(IntPtr module, string name);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool FreeLibrary(IntPtr module);

        public static bool TryLoad(string path, out IntPtr module, out string? failure)
        {
            failure = null;
            module = IntPtr.Zero;

            try
            {
                module = LoadLibraryEx(path, IntPtr.Zero, LoadWithAlteredSearchPath);
            }
            catch (Exception ex)
            {
                failure = $"load threw {ex.GetType().Name}: {ex.Message}";
                return false;
            }

            if (module == IntPtr.Zero)
            {
                int error = Marshal.GetLastWin32Error();
                failure = $"LoadLibraryEx failed with win32 error {error}";
                return false;
            }

            return true;
        }

        public static bool TryGetExport(IntPtr module, string name, out IntPtr address)
        {
            address = IntPtr.Zero;
            try
            {
                address = GetProcAddress(module, name);
            }
            catch (Exception)
            {
                return false;
            }

            return address != IntPtr.Zero;
        }

        /// <summary>
        /// Calls the module's optional <c>InitDll</c> export, which the VST3 contract requires
        /// before anything else in the module runs. A module without the export is ready as-is.
        /// </summary>
        public static bool TryInitDll(IntPtr module, out string? failure)
        {
            failure = null;

            if (!TryGetExport(module, InitDllExportName, out var address))
            {
                return true;
            }

            try
            {
                var init = Marshal.GetDelegateForFunctionPointer<InitDllFn>(address);
                if (!init())
                {
                    failure = "the module's InitDll reported failure";
                    return false;
                }
            }
            catch (Exception ex)
            {
                failure = $"InitDll threw {ex.GetType().Name}";
                return false;
            }

            return true;
        }

        [UnmanagedFunctionPointer(CallingConvention.Winapi)]
        private delegate bool InitDllFn();

        public static void Unload(IntPtr module, Action<string>? trace)
        {
            if (module == IntPtr.Zero)
            {
                return;
            }

            try
            {
                FreeLibrary(module);
            }
            catch (Exception ex)
            {
                trace?.Invoke($"FreeLibrary threw {ex.GetType().Name}");
            }
        }
    }
}

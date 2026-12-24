using System.Runtime.InteropServices;
using System.Text;

namespace DayouDock.Native;

[ComImport, Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IShellItem
{
    [PreserveSig] int BindToHandler(nint bindCtx, ref Guid handlerId, ref Guid iid, out nint result);
    [PreserveSig] int GetParent(out nint parent);
    [PreserveSig] int GetDisplayName(uint kind, [MarshalAs(UnmanagedType.LPWStr)] out string name);
    [PreserveSig] int GetAttributes(uint mask, out uint attributes);
    [PreserveSig] int Compare(nint other, uint hint, out int order);
}

/// <summary>Identifies a shell property: a property set plus an index inside it.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct PROPERTYKEY
{
    public Guid FormatId;
    public uint PropertyId;
    public PROPERTYKEY(string formatId, uint propertyId) { FormatId = new Guid(formatId); PropertyId = propertyId; }
}

/// <summary>Shell item with direct access to its properties. Declared flat, in vtable order; only the members used are real.</summary>
[ComImport, Guid("7E9FB0D3-919F-4307-AB2E-9B1860310C93"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IShellItem2
{
    void BindToHandler();                          // IShellItem
    void GetParent();
    void GetDisplayName();
    void GetAttributes();
    void Compare();
    void GetPropertyStore();                       // IShellItem2
    void GetPropertyStoreWithCreateObject();
    void GetPropertyStoreForKeys();
    void GetPropertyDescriptionList();
    void Update();
    void GetProperty();
    void GetCLSID();
    void GetFileTime();
    void GetInt32();
    /// <summary>String value of a property (to be freed with CoTaskMemFree); fails when the item does not have it.</summary>
    [PreserveSig] int GetString(ref PROPERTYKEY key, out nint value);
    void GetUInt32();
    void GetUInt64();
    [PreserveSig] int GetBool(ref PROPERTYKEY key, out int value);
}

[ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IShellLinkW
{
    [PreserveSig] int GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder file, int max, nint findData, uint flags);
    [PreserveSig] int GetIDList(out nint idList);
    [PreserveSig] int SetIDList(nint idList);
    [PreserveSig] int GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder name, int max);
    [PreserveSig] int SetDescription([MarshalAs(UnmanagedType.LPWStr)] string name);
    [PreserveSig] int GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder dir, int max);
    [PreserveSig] int SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string dir);
    [PreserveSig] int GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder args, int max);
    [PreserveSig] int SetArguments([MarshalAs(UnmanagedType.LPWStr)] string args);
    [PreserveSig] int GetHotkey(out ushort hotkey);
    [PreserveSig] int SetHotkey(ushort hotkey);
    [PreserveSig] int GetShowCmd(out int showCmd);
    [PreserveSig] int SetShowCmd(int showCmd);
    [PreserveSig] int GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder iconPath, int max, out int iconIndex);
    [PreserveSig] int SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string iconPath, int iconIndex);
    [PreserveSig] int SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string path, uint reserved);
    [PreserveSig] int Resolve(nint window, uint flags);
    [PreserveSig] int SetPath([MarshalAs(UnmanagedType.LPWStr)] string path);
}

[ComImport, Guid("000214E6-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IShellFolder
{
    void ParseDisplayName();
    /// <summary>Enumerates the folder's children; null when the folder is empty.</summary>
    [PreserveSig] int EnumObjects(nint window, uint flags, out IEnumIDList? enumerator);
    void BindToObject();
    [PreserveSig] int BindToStorage(nint pidl, nint reserved, ref Guid iid, out nint result);
    void CompareIDs();
    void CreateViewObject();
    void GetAttributesOf();
    void GetUIObjectOf();
    void GetDisplayNameOf();
    void SetNameOf();
}

[ComImport, Guid("000214F2-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IEnumIDList
{
    /// <summary>Fetches one ID list (to be freed with CoTaskMemFree). Returns S_FALSE when there is nothing left.</summary>
    [PreserveSig] int Next(uint count, out nint pidl, out uint fetched);
    [PreserveSig] int Skip(uint count);
    [PreserveSig] int Reset();
    void Clone(out nint enumerator);
}

[ComImport, Guid("0000010B-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IPersistFile
{
    void GetClassID(out Guid classId);
    [PreserveSig] int IsDirty();
    void Load([MarshalAs(UnmanagedType.LPWStr)] string fileName, uint mode);
    void Save([MarshalAs(UnmanagedType.LPWStr)] string fileName, bool remember);
    void SaveCompleted([MarshalAs(UnmanagedType.LPWStr)] string fileName);
    void GetCurFile([MarshalAs(UnmanagedType.LPWStr)] out string fileName);
}

[ComImport, Guid("D57C7288-D4AD-4768-BE02-9D969532D960"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IFileOpenDialog
{
    [PreserveSig] int Show(nint parent);
    void SetFileTypes(uint count, nint filters);
    void SetFileTypeIndex(uint index);
    void GetFileTypeIndex(out uint index);
    void Advise(nint events, out uint cookie);
    void Unadvise(uint cookie);
    void SetOptions(uint options);
    void GetOptions(out uint options);
    void SetDefaultFolder(nint folder);
    void SetFolder(nint folder);
    void GetFolder(out nint folder);
    void GetCurrentSelection(out nint item);
    void SetFileName([MarshalAs(UnmanagedType.LPWStr)] string name);
    void GetFileName([MarshalAs(UnmanagedType.LPWStr)] out string name);
    void SetTitle([MarshalAs(UnmanagedType.LPWStr)] string title);
    void SetOkButtonLabel([MarshalAs(UnmanagedType.LPWStr)] string label);
    void SetFileNameLabel([MarshalAs(UnmanagedType.LPWStr)] string label);
    void GetResult(out IShellItem item);
    void AddPlace(nint place, uint alignment);
    void SetDefaultExtension([MarshalAs(UnmanagedType.LPWStr)] string extension);
    void Close(int result);
    void SetClientGuid(ref Guid guid);
    void ClearClientData();
    void SetFilter(nint filter);
    void SetResults(nint items);
    void GetResults(out nint items);
    void GetSelectedItems(out nint items);
}

/// <summary>What a multi-select file dialog hands back. Only the three members the files sheet needs are declared.</summary>
[ComImport, Guid("B63C76E3-27BC-473F-A42B-40F4D26A7891"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IShellItemArray
{
    [PreserveSig] int GetCount(out uint count);
    [PreserveSig] int GetItemAt(uint index, out IShellItem item);
}

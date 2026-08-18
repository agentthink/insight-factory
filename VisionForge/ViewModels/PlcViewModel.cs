using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using VisionForge.Commands;
using VisionForge.Plc;
using VisionForge.Services;

namespace VisionForge.ViewModels;

/// <summary>PLC 配置、地址库和当前会话的唯一界面状态入口。</summary>
public sealed class PlcViewModel : ViewModelBase, IDisposable
{
    private readonly PlcSessionService session;
    private readonly PlcStorageService storage;
    private readonly AuditLogService audit;
    private readonly SynchronizationContext? uiContext;
    private string ipAddress = string.Empty;
    private string portText = string.Empty;
    private string status = "PLC：未配置";
    private PlcBrand? brand;
    private PlcAddressRow? selected;
    private bool busy;
    private bool addressDirty;
    private bool inconsistent;
    private bool trackAddressChanges;

    public PlcViewModel(PlcSessionService session, PlcStorageService storage, AuditLogService audit)
    {
        this.session = session;
        this.storage = storage;
        this.audit = audit;
        uiContext = SynchronizationContext.Current;
        Addresses.CollectionChanged += AddressesChanged;
        try
        {
            PlcStorageLoadResult saved = storage.Load();
            inconsistent = saved.IsInconsistent;
            if (saved.Connection is { } connection)
            {
                brand = connection.Brand;
                ipAddress = connection.IpAddress;
                portText = connection.Port.ToString();
                // 仅创建正式断开会话；绝不在启动阶段打开 TCP 连接。
                session.ReplaceAsync(connection).GetAwaiter().GetResult();
                foreach (PlcAddressDefinition item in saved.Addresses) AddRow(item);
                status = "PLC：已加载配置，未连接";
            }
            else if (inconsistent)
            {
                status = "PLC 地址库孤立：缺少 connection.json，只能原样导出备份。";
            }
        }
        catch (Exception exception)
        {
            inconsistent = true;
            status = "PLC 配置损坏：" + exception.Message + "。已锁定，避免覆盖原文件。";
            audit.Record("PLC_STORAGE_LOAD", "FAILED", exception.Message);
        }

        trackAddressChanges = true;
        addressDirty = false;

        audit.Record("PLC_HSL_LICENSE", HslPlcDeviceFactory.LicenseStatus.ToString(), "status-only");
        SaveCommand = new RelayCommand(() => _ = SaveAsync(), () => CanEditConfiguration);
        TestCommand = new RelayCommand(() => _ = TestAsync(), () => CanEditConfiguration && HasConfiguration);
        ConnectCommand = new RelayCommand(() => _ = ConnectAsync(), () => !busy && HasConfiguration && !session.IsConnected && !inconsistent);
        DisconnectCommand = new RelayCommand(() => _ = DisconnectAsync(), () => !busy && session.IsConnected);
        AddCommand = new RelayCommand(AddAddress, () => CanEditAddresses);
        DeleteCommand = new RelayCommand(DeleteAddress, () => CanEditAddresses && SelectedAddress is not null);
        SaveAddressesCommand = new RelayCommand(() => _ = SaveAddressesAsync(), () => CanEditAddresses && IsAddressDirty);
        ReadCommand = new RelayCommand(() => _ = ReadSelectedAsync(), () => !busy && session.IsConnected && SelectedAddress is not null);
        ImportCommand = new RelayCommand(() => _ = ImportFromDialogAsync(), () => CanEditAddresses);
        ExportCommand = new RelayCommand(Export, () => HasConfiguration || inconsistent);
        RefreshConfigurationCommand = new RelayCommand(() => _ = RefreshConfigurationAsync(), () => !busy && !session.IsConnected && inconsistent);
    }

    public Array Brands => Enum.GetValues(typeof(PlcBrand));
    public Array DataTypes => Enum.GetValues(typeof(PlcDataType));
    public ObservableCollection<PlcAddressRow> Addresses { get; } = new();
    public IDirtyDecisionService? DirtyDecisionService { get; set; }
    public PlcBrand? Brand { get => brand; set { if (SetProperty(ref brand, value)) Refresh(); } }
    public string IpAddress { get => ipAddress; set { if (SetProperty(ref ipAddress, value)) Refresh(); } }
    public string PortText { get => portText; set { if (SetProperty(ref portText, value)) Refresh(); } }
    public string Status { get => status; private set => SetProperty(ref status, value); }
    public PlcAddressRow? SelectedAddress { get => selected; set { if (SetProperty(ref selected, value)) Refresh(); } }
    public bool HasConfiguration => !inconsistent && brand is not null && !string.IsNullOrWhiteSpace(ipAddress) && !string.IsNullOrWhiteSpace(portText);
    public bool IsAddressDirty => addressDirty;
    public bool IsInconsistent => inconsistent;
    public bool CanEditConfiguration => !busy && !session.IsConnected && !inconsistent;
    public bool CanEditAddresses => !busy && !session.IsConnected && HasConfiguration && !inconsistent && session.Definition?.Brand == brand;
    public bool IsAddressGridReadOnly => !CanEditAddresses;
    public bool PlcCanEditCurrentValue => !busy && session.IsConnected && !inconsistent;
    public bool IsCurrentValueReadOnly => !PlcCanEditCurrentValue;
    public string LicenseStatus => HslPlcDeviceFactory.LicenseStatus switch
    {
        HslLicenseStatus.Licensed => "HSL 授权：已配置",
        HslLicenseStatus.NotConfiguredTrial => "HSL 授权：未配置（试用/运行限制由 HSL 返回）",
        _ => "HSL 授权：无效或受限"
    };

    public RelayCommand SaveCommand { get; }
    public RelayCommand TestCommand { get; }
    public RelayCommand ConnectCommand { get; }
    public RelayCommand DisconnectCommand { get; }
    public RelayCommand AddCommand { get; }
    public RelayCommand DeleteCommand { get; }
    public RelayCommand SaveAddressesCommand { get; }
    public RelayCommand ReadCommand { get; }
    public RelayCommand ImportCommand { get; }
    public RelayCommand ExportCommand { get; }
    public RelayCommand RefreshConfigurationCommand { get; }

    public async Task SaveAsync()
    {
        await RunAsync(async () =>
        {
            PlcConnectionDefinition definition = BuildDefinition();
            if (session.Definition is { } old && old.Brand != definition.Brand)
            {
                if (!await ResolveDirtyAsync(saveDefinition: old).ConfigureAwait(false)) return;
                if (Addresses.Count > 0) throw new InvalidOperationException("地址库不为空时不能更换 PLC 品牌。");
            }
            storage.SaveConnection(definition);
            if (session.Definition is { } previous && previous.Brand != definition.Brand)
                storage.SaveAddresses(definition, Array.Empty<PlcAddressDefinition>());
            string? error = await session.ReplaceAsync(definition).ConfigureAwait(false);
            if (error is not null) throw new InvalidOperationException(error);
            SetStatus("PLC 配置已保存，未自动连接。");
        }).ConfigureAwait(false);
    }

    public Task TestAsync() => RunAsync(async () =>
    {
        string? error = await session.TestAsync(BuildDefinition()).ConfigureAwait(false);
        if (error is not null) throw new InvalidOperationException(error);
        SetStatus("PLC 协议连接测试成功；正式会话仍保持未连接。");
    });

    public Task ConnectAsync() => RunAsync(async () =>
    {
        if (!HasConfiguration || session.Definition is null) throw new InvalidOperationException("请先保存有效 PLC 配置。");
        string? error = await session.ConnectAsync().ConfigureAwait(false);
        if (error is not null) throw new InvalidOperationException(error);
        SetStatus("PLC：已连接");
    });

    public Task DisconnectAsync() => RunAsync(async () =>
    {
        await session.DisconnectAsync().ConfigureAwait(false);
        SetStatus("PLC：已断开；当前值为上次会话值，已标灰且不可编辑。");
    });

    public Task ReadSelectedAsync()
    {
        PlcAddressRow? row = SelectedAddress;
        if (row is null) return Task.CompletedTask;
        return RunAsync(async () =>
        {
            PlcAddressDefinition item = ValidateCurrentAddress(row);
            PlcReadResult result = await session.ReadAsync(item).ConfigureAwait(false);
            if (!result.Success) throw new InvalidOperationException(result.Error);
            Publish(() => row.CurrentValue = PlcValidation.FormatValue(result.Value));
            SetStatus($"已读取 {item.Name}");
        });
    }

    public Task WriteCurrentValueAsync(PlcAddressRow row, string proposed)
    {
        if (!session.IsConnected) { SetStatus("PLC 未连接，当前值为上次会话值，不能编辑。"); return Task.CompletedTask; }
        return RunAsync(async () =>
        {
            PlcAddressDefinition item = ValidateCurrentAddress(row);
            object value = PlcValidation.ParseValue(item.DataType, proposed);
            string? error = await session.WriteAsync(item, value).ConfigureAwait(false);
            if (error is not null) throw new InvalidOperationException(error);
            PlcReadResult readback = await session.ReadAsync(item, PlcReadPhase.Readback).ConfigureAwait(false);
            if (!readback.Success) throw new InvalidOperationException(readback.Error);
            string actual = PlcValidation.FormatValue(readback.Value);
            Publish(() => row.CurrentValue = actual);
            SetStatus($"已写入并回读 {item.Name}");
            audit.Record("PLC_WRITE", "SUCCESS", $"address={item.Address}; name={item.Name}; type={item.DataType}; target={proposed}; readback={actual}");
        });
    }

    public async Task<bool> PrepareShutdownAsync()
    {
        if (!await ResolveDirtyAsync().ConfigureAwait(false)) return false;
        return true;
    }

    public async Task<bool> ResolveDirtyAsync(bool restoreDiscardedAddresses = true, PlcConnectionDefinition? saveDefinition = null)
    {
        if (!IsAddressDirty) return true;
        if (DirtyDecisionService is null) throw new InvalidOperationException("PLC 地址库有未保存修改；关闭前必须保存、放弃或取消。");
        return await DirtyDecisionService.DecideAsync().ConfigureAwait(false) switch
        {
            DirtyDecision.Save => await SaveAddressesForDecisionAsync(saveDefinition).ConfigureAwait(false),
            DirtyDecision.Discard => !restoreDiscardedAddresses || DiscardAddressChanges(),
            _ => false
        };
    }

    private Task<bool> SaveAddressesForDecisionAsync(PlcConnectionDefinition? definition = null)
    {
        try { SaveAddressesCore(definition ?? BuildDefinition()); return Task.FromResult(true); }
        catch { return Task.FromResult(false); }
    }

    private bool DiscardAddressChanges()
    {
        PlcStorageLoadResult saved = storage.Load();
        if (saved.IsInconsistent || saved.Connection is null) return false;
        trackAddressChanges = false;
        foreach (PlcAddressRow row in Addresses) row.PropertyChanged -= AddressChanged;
        Addresses.Clear();
        foreach (PlcAddressDefinition item in saved.Addresses) AddRow(item);
        trackAddressChanges = true;
        addressDirty = false;
        SetStatus("已放弃未保存的 PLC 地址修改。");
        Refresh();
        return true;
    }

    private Task SaveAddressesAsync() => RunAsync(() =>
    {
        SaveAddressesCore(BuildDefinition());
        return Task.CompletedTask;
    });

    private void SaveAddressesCore(PlcConnectionDefinition definition)
    {
        storage.SaveAddresses(definition, Addresses.Select(x => x.Definition));
        addressDirty = false;
        SetStatus("PLC 地址库已保存。");
        Refresh();
    }

    private void AddAddress()
    {
        AddRow(new PlcAddressDefinition(brand == PlcBrand.OmronFins ? "D0" : "MW0", "新地址", PlcDataType.Int16));
        MarkDirty();
    }

    private void DeleteAddress()
    {
        if (SelectedAddress is not null) Addresses.Remove(SelectedAddress);
    }

    public async Task<bool> ImportAsync(string path)
    {
        Publish(() => { busy = true; Refresh(); });
        try
        {
            if (!await ResolveDirtyAsync(restoreDiscardedAddresses: false).ConfigureAwait(false)) return false;
            IReadOnlyList<PlcAddressDefinition> imported = storage.Import(path, BuildDefinition());
            ReplaceAddresses(imported);
            MarkDirty();
            SetStatus("已导入地址定义，尚未保存。");
            audit.Record("PLC_IMPORT", "SUCCESS", $"count={imported.Count}");
            return true;
        }
        catch (Exception exception)
        {
            SetStatus("导入失败：" + exception.Message);
            audit.Record("PLC_IMPORT", "FAILED", exception.Message);
            return false;
        }
        finally { Publish(() => { busy = false; Refresh(); }); }
    }

    private async Task ImportFromDialogAsync()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog { Filter = "JSON 文件|*.json" };
        if (dialog.ShowDialog() == true) await ImportAsync(dialog.FileName);
    }

    public Task RefreshConfigurationAsync() => RunAsync(async () =>
    {
        PlcStorageLoadResult loaded = storage.Load();
        if (loaded.IsInconsistent)
        {
            inconsistent = true;
            SetStatus("PLC 配置仍处于保护状态；请在应用外修复或移走损坏文件后再次刷新。");
            return;
        }

        if (loaded.Connection is not { } connection)
        {
            inconsistent = false;
            brand = null;
            ipAddress = string.Empty;
            portText = string.Empty;
            ReplaceAddresses(Array.Empty<PlcAddressDefinition>());
            addressDirty = false;
            SetStatus("PLC：未配置");
            Refresh();
            return;
        }

        string? error = await session.ReplaceAsync(connection).ConfigureAwait(false);
        if (error is not null) throw new InvalidOperationException(error);
        Publish(() =>
        {
            inconsistent = false;
            brand = connection.Brand;
            ipAddress = connection.IpAddress;
            portText = connection.Port.ToString();
            ReplaceAddresses(loaded.Addresses);
            addressDirty = false;
            Status = "PLC 配置已刷新，未连接。";
            OnPropertyChanged(nameof(Brand));
            OnPropertyChanged(nameof(IpAddress));
            OnPropertyChanged(nameof(PortText));
            Refresh();
        });
    });

    private void Export()
    {
        var dialog = new Microsoft.Win32.SaveFileDialog { Filter = "JSON 文件|*.json", FileName = "plc-addresses.json" };
        if (dialog.ShowDialog() != true) return;
        try
        {
            if (inconsistent) storage.ExportOrphan(dialog.FileName);
            else storage.Export(dialog.FileName, BuildDefinition(), Addresses.Select(x => x.Definition));
            SetStatus(inconsistent ? "孤立地址库已原样导出备份。" : "PLC 地址库已导出。");
        }
        catch (Exception exception) { SetStatus("导出失败：" + exception.Message); }
    }

    private PlcConnectionDefinition BuildDefinition() => brand is { } selectedBrand
        ? PlcValidation.NormalizeConnection(new PlcConnectionDefinition(selectedBrand, ipAddress, int.TryParse(portText, out int port) ? port : 0))
        : throw new InvalidOperationException("请选择 PLC 品牌。");
    private PlcAddressDefinition ValidateCurrentAddress(PlcAddressRow row) => PlcValidation.NormalizeAddress(session.Definition?.Brand ?? throw new InvalidOperationException("PLC 未配置。"), row.Definition);
    private void AddRow(PlcAddressDefinition definition)
    {
        var row = new PlcAddressRow(definition);
        row.PropertyChanged += AddressChanged;
        Addresses.Add(row);
    }
    private void ReplaceAddresses(IEnumerable<PlcAddressDefinition> definitions)
    {
        trackAddressChanges = false;
        foreach (PlcAddressRow row in Addresses) row.PropertyChanged -= AddressChanged;
        Addresses.Clear();
        foreach (PlcAddressDefinition definition in definitions) AddRow(definition);
        trackAddressChanges = true;
    }
    private void AddressesChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.OldItems is not null) foreach (PlcAddressRow row in e.OldItems) row.PropertyChanged -= AddressChanged;
        if (trackAddressChanges) MarkDirty();
    }
    private void AddressChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (trackAddressChanges && (e.PropertyName is nameof(PlcAddressRow.Address) or nameof(PlcAddressRow.Name) or nameof(PlcAddressRow.DataType))) MarkDirty();
    }
    private void MarkDirty() { addressDirty = true; Refresh(); }
    private async Task RunAsync(Func<Task> action)
    {
        Publish(() => { busy = true; Refresh(); });
        try { await action().ConfigureAwait(false); audit.Record("PLC", "SUCCESS", Status); }
        catch (Exception exception) { Publish(() => Status = "PLC 操作失败：" + exception.Message); audit.Record("PLC", "FAILED", exception.Message); }
        finally { Publish(() => { busy = false; Refresh(); }); }
    }
    private void Publish(Action action)
    {
        if (uiContext is null || SynchronizationContext.Current == uiContext) action();
        else uiContext.Post(_ => action(), null);
    }
    private void SetStatus(string value) => Publish(() => Status = value);
    private void Refresh()
    {
        foreach (RelayCommand command in new[] { SaveCommand, TestCommand, ConnectCommand, DisconnectCommand, AddCommand, DeleteCommand, SaveAddressesCommand, ReadCommand, ImportCommand, ExportCommand, RefreshConfigurationCommand }) command.RaiseCanExecuteChanged();
        OnPropertyChanged(nameof(HasConfiguration)); OnPropertyChanged(nameof(CanEditConfiguration)); OnPropertyChanged(nameof(CanEditAddresses));
        OnPropertyChanged(nameof(IsAddressGridReadOnly)); OnPropertyChanged(nameof(PlcCanEditCurrentValue)); OnPropertyChanged(nameof(IsCurrentValueReadOnly)); OnPropertyChanged(nameof(IsAddressDirty));
    }
    public Task ShutdownAsync() => session.ShutdownAsync();
    public string CleanupDescription => session.CleanupDescription;
    public void Dispose() => session.Dispose();
}

public sealed class PlcAddressRow : ViewModelBase
{
    private string address;
    private string name;
    private string currentValue = string.Empty;
    private PlcDataType dataType;
    public PlcAddressRow(PlcAddressDefinition definition) { address = definition.Address; name = definition.Name; dataType = definition.DataType; }
    public string Address { get => address; set => SetProperty(ref address, value); }
    public string Name { get => name; set => SetProperty(ref name, value); }
    public PlcDataType DataType { get => dataType; set => SetProperty(ref dataType, value); }
    public string CurrentValue { get => currentValue; set => SetProperty(ref currentValue, value); }
    public PlcAddressDefinition Definition => new(Address, Name, DataType);
}

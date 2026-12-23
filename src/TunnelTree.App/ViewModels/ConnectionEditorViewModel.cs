using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using TunnelTree.Core;

namespace TunnelTree.App.ViewModels;

public sealed class ConnectionEditorViewModel : INotifyPropertyChanged
{
    private readonly TunnelTreeConfiguration _configuration;
    private string? _name;
    private string? _selectedSection;
    private string? _selectedProtocol;
    private IEnumerable<string> _sections = Array.Empty<string>();
    private IEnumerable<string> _protocols = Array.Empty<string>();
    private bool _selectedSectionChanged;
    private bool _selectedProtocolChanged;

    public event PropertyChangedEventHandler? PropertyChanged;

    public ConnectionEditorViewModel(VpnConnection? original, TunnelTreeConfiguration configuration)
    {
        _configuration = configuration ?? throw new ArgumentNullException(nameof(configuration));
        _name = original?.Name;
        _selectedSection = original?.Section;
    }

    public VpnConnection? Result { get; set; }

    public string? Name
    {
        get => _name;
        set { if (Set(ref _name, value)) OnPropertyChanged(); }
    }

    public IEnumerable<string> Sections
    {
        get => _sections;
        set { if (Set(ref _sections, value)) OnPropertyChanged(); }
    }

    public string? SelectedSection
    {
        get => _selectedSection;
        set
        {
            if (Set(ref _selectedSection, value))
            {
                _selectedSectionChanged = true;
                OnPropertyChanged();
            }
        }
    }

    public IEnumerable<string> Protocols
    {
        get => _protocols;
        set { if (Set(ref _protocols, value)) OnPropertyChanged(); }
    }

    public string? SelectedProtocol
    {
        get => _selectedProtocol;
        set
        {
            if (Set(ref _selectedProtocol, value))
            {
                _selectedProtocolChanged = true;
                OnPropertyChanged();
            }
        }
    }

    public bool SelectedSectionChanged
    {
        get => _selectedSectionChanged;
        set { if (Set(ref _selectedSectionChanged, value)) OnPropertyChanged(); }
    }

    public bool SelectedProtocolChanged
    {
        get => _selectedProtocolChanged;
        set { if (Set(ref _selectedProtocolChanged, value)) OnPropertyChanged(); }
    }

    private bool Set<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        OnPropertyChanged(propertyName);
        return true;
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}

using System;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Input;
using FleetLedger.Application.DTOs;
using FleetLedger.Application.Interfaces;

namespace FleetLedger.WPF.ViewModels;

public class FirstRunSetupViewModel : ViewModelBase
{
    private readonly IAuthService _authService;

    public event Action<OwnerDto>? SetupCompleted;

    private string _fullName = string.Empty;
    public string FullName
    {
        get => _fullName;
        set => SetProperty(ref _fullName, value);
    }

    private string _username = string.Empty;
    public string Username
    {
        get => _username;
        set => SetProperty(ref _username, value);
    }

    private string _password = string.Empty;
    public string Password
    {
        get => _password;
        set => SetProperty(ref _password, value);
    }

    private string _confirmPassword = string.Empty;
    public string ConfirmPassword
    {
        get => _confirmPassword;
        set => SetProperty(ref _confirmPassword, value);
    }

    private string? _email;
    public string? Email
    {
        get => _email;
        set => SetProperty(ref _email, value);
    }

    private string? _phoneNumber;
    public string? PhoneNumber
    {
        get => _phoneNumber;
        set => SetProperty(ref _phoneNumber, value);
    }

    private string? _errorMessage;
    public string? ErrorMessage
    {
        get => _errorMessage;
        set => SetProperty(ref _errorMessage, value);
    }

    public IAsyncRelayCommand CreateOwnerCommand { get; }

    public FirstRunSetupViewModel(IAuthService authService)
    {
        _authService = authService;
        CreateOwnerCommand = new AsyncRelayCommand(ExecuteCreateOwnerAsync, () => !IsBusy);
    }

    private async Task ExecuteCreateOwnerAsync()
    {
        ErrorMessage = null;

        if (string.IsNullOrWhiteSpace(FullName))
        {
            ErrorMessage = "Please enter your full name.";
            return;
        }

        if (string.IsNullOrWhiteSpace(Username) || Username.Length < 3)
        {
            ErrorMessage = "Username must be at least 3 characters.";
            return;
        }

        if (string.IsNullOrWhiteSpace(Password) || Password.Length < 6)
        {
            ErrorMessage = "Password must be at least 6 characters.";
            return;
        }

        if (Password != ConfirmPassword)
        {
            ErrorMessage = "Passwords do not match.";
            return;
        }

        IsBusy = true;
        try
        {
            var dto = new CreateOwnerDto(Username, Password, FullName, Email, PhoneNumber);
            var result = await _authService.InitializeOwnerAsync(dto);

            if (result.IsSuccess && result.Value != null)
            {
                SetupCompleted?.Invoke(result.Value);
            }
            else
            {
                ErrorMessage = result.ErrorMessage ?? "Failed to initialize owner account.";
            }
        }
        catch (Exception ex)
        {
            ErrorMessage = $"Error: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }
}

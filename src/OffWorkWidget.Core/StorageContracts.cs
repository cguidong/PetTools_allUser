#nullable enable
using System;
using System.Threading;
using System.Threading.Tasks;

namespace OffWorkWidget
{
    /// <summary>
    /// Domain repository contract for coins, effect unlocks, and effect parameters.
    /// </summary>
    internal interface ICoinShopRepository
    {
        int CoinCount { get; }
        int CoinBalance { get; }
        int SelectedEffect { get; }
        event Action? BalanceChanged;
        event Action? EffectUnlockedChanged;
        event Action? EffectParametersChanged;

        bool AllShopEffectsUnlocked();
        bool EffectUnlocked(int effect);
        EffectParameters GetEffectParameters(int effect);
        void SetEffectParameters(int effect, EffectParameters value);
        int AddCoin();
        bool UnlockEffect(int effect);
        void SelectEffect(int effect);
    }

    /// <summary>
    /// Domain repository contract for 3D Koi growth, feeding, breeding, and hunger state.
    /// </summary>
    internal interface IKoiColonyRepository
    {
        int Koi3DGrowthDays { get; }
        int Koi3DSingleCompanionDays { get; }
        int Koi3DSingleVariant { get; }
        bool Koi3DFedToday { get; }
        double Koi3DGrowthScale { get; }
        bool Koi3DBreedingEnabled { get; }
        int Koi3DWaterStyle { get; }
        bool Koi3DHungryInteractionEnabled { get; }
        bool Koi3DMultiFishFollowEnabled { get; }
        double Koi3DHungryFollowHours { get; }
        DateTimeOffset Koi3DLastFeedUtc { get; }

        void SetKoi3DWaterStyle(int style);
        void SetKoi3DHungryInteractionEnabled(bool enabled);
        void SetKoi3DHungryFollowHours(double hours);
        void SetKoi3DMultiFishFollowEnabled(bool enabled);
        void RecordKoi3DFeedInteraction();
        (double Scale, int Variant, int Gender)[] GetKoi3DActiveColony();
        bool EvaluateKoi3DHunger(Settings? settings = null);
    }

    /// <summary>
    /// Domain repository contract for DPAPI-sealed salary and PBKDF2 privacy credentials.
    /// </summary>
    internal interface ICredentialsRepository
    {
        bool HasPassword { get; }
        int UnlockFailures { get; }

        decimal LoadSalary();
        void SaveSalary(decimal value);
        bool Verify(string password);
        void SetInitialPassword(string password);
        void ChangePassword(string oldPassword, string newPassword);
        void ResetPasswordAndSalary(string password);
        Task ResetPasswordAndSalaryAsync(string password, CancellationToken cancellationToken = default);
    }
}

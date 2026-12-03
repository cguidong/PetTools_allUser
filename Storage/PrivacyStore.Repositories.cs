#nullable enable
using System;
using System.Threading;
using System.Threading.Tasks;

namespace OffWorkWidget
{
    public sealed partial class PrivacyStore : ICoinShopRepository, IKoiColonyRepository, ICredentialsRepository
    {
        internal ICoinShopRepository CoinShop => this;
        internal IKoiColonyRepository KoiColony => this;
        internal ICredentialsRepository Credentials => this;

        // Explicit forwarding for internal-scoped domain repository contracts
        event Action? ICoinShopRepository.BalanceChanged
        {
            add => BalanceChanged += value;
            remove => BalanceChanged -= value;
        }

        event Action? ICoinShopRepository.EffectUnlockedChanged
        {
            add => EffectUnlockedChanged += value;
            remove => EffectUnlockedChanged -= value;
        }

        event Action? ICoinShopRepository.EffectParametersChanged
        {
            add => EffectParametersChanged += value;
            remove => EffectParametersChanged -= value;
        }

        bool ICoinShopRepository.AllShopEffectsUnlocked() => AllShopEffectsUnlocked();
        EffectParameters ICoinShopRepository.GetEffectParameters(int effect) => GetEffectParameters(effect);
        void ICoinShopRepository.SetEffectParameters(int effect, EffectParameters value) => SetEffectParameters(effect, value);

        int IKoiColonyRepository.Koi3DGrowthDays => Koi3DGrowthDays;
        int IKoiColonyRepository.Koi3DSingleCompanionDays => Koi3DSingleCompanionDays;
        int IKoiColonyRepository.Koi3DSingleVariant => Koi3DSingleVariant;
        bool IKoiColonyRepository.Koi3DFedToday => Koi3DFedToday;
        double IKoiColonyRepository.Koi3DGrowthScale => Koi3DGrowthScale;
        bool IKoiColonyRepository.Koi3DBreedingEnabled => Koi3DBreedingEnabled;
        int IKoiColonyRepository.Koi3DWaterStyle => Koi3DWaterStyle;
        bool IKoiColonyRepository.Koi3DHungryInteractionEnabled => Koi3DHungryInteractionEnabled;
        bool IKoiColonyRepository.Koi3DMultiFishFollowEnabled => Koi3DMultiFishFollowEnabled;
        double IKoiColonyRepository.Koi3DHungryFollowHours => Koi3DHungryFollowHours;
        DateTimeOffset IKoiColonyRepository.Koi3DLastFeedUtc => Koi3DLastFeedUtc;
        void IKoiColonyRepository.SetKoi3DWaterStyle(int style) => SetKoi3DWaterStyle(style);
        void IKoiColonyRepository.SetKoi3DHungryInteractionEnabled(bool enabled) => SetKoi3DHungryInteractionEnabled(enabled);
        void IKoiColonyRepository.SetKoi3DHungryFollowHours(double hours) => SetKoi3DHungryFollowHours(hours);
        void IKoiColonyRepository.SetKoi3DMultiFishFollowEnabled(bool enabled) => SetKoi3DMultiFishFollowEnabled(enabled);
        void IKoiColonyRepository.RecordKoi3DFeedInteraction() => RecordKoi3DFeedInteraction();
        (double Scale, int Variant, int Gender)[] IKoiColonyRepository.GetKoi3DActiveColony() => GetKoi3DActiveColony();
        bool IKoiColonyRepository.EvaluateKoi3DHunger(Settings? settings) => EvaluateKoi3DHunger(settings);
    }
}

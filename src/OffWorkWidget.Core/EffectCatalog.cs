#nullable enable
using System;
using System.Collections.Generic;

namespace OffWorkWidget
{
    internal readonly record struct EffectParameters(int Count, double Speed, double Size, int Opacity, double Wind)
    {
        internal static EffectParameters GetDefaults(int effect) => EffectCatalog.GetDefaults(effect);

        internal static (int Min, int Max) GetCountRange(int effect) => EffectCatalog.GetCountRange(effect);

        internal bool IsValid => Count is >= 2 and <= 55 && Speed is >= .3 and <= 2.2 &&
            Size is >= .5 and <= 1.8 && Opacity is >= 0 and <= 100 && Wind is >= -1.5 and <= 1.5;

        internal bool IsValidFor(int effect)
        {
            var (min, max) = EffectCatalog.GetCountRange(effect);
            int minOp = EffectCatalog.GetMinOpacity(effect);
            return Count >= min && Count <= max && Speed is >= .3 and <= 2.2 &&
                Size is >= .5 and <= 1.8 && Opacity >= minOp && Opacity <= 100 && Wind is >= -1.5 and <= 1.5;
        }
    }

    internal sealed record EffectDescriptor(
        int Id,
        string Name,
        string Asset,
        int Price,
        EffectParameters Defaults,
        int MinCount,
        int MaxCount,
        bool HasCountSlider = true,
        bool HasSpeedSlider = true,
        bool HasSizeSlider = true,
        bool HasWindSlider = false,
        int MinOpacity = 20,
        string OpacityLabel = "透明度",
        string ParameterSectionTitle = "特效设置",
        bool UsesCelestialLightHeading = false);

    /// <summary>
    /// Single declarative registry for every ambient / shop effect.
    /// Eliminates duplicated ID, price, name, asset, default-parameter, slider-visibility,
    /// and heading-contrast tables across PrivacyStore, SettingsWindow, and MainWindow.
    /// </summary>
    internal static class EffectCatalog
    {
        internal const int NoneId = 0;
        internal const int Koi3DId = 23;
        internal const int Earth3DId = 25;
        internal const int Moon3DId = 26;

        private static readonly EffectDescriptor[] all =
        {
            new(0,  "默认",     "preview-none.svg",          0,    new(6, 1, 1, 100, 0),    2, 12, HasCountSlider: false, HasSpeedSlider: false, HasSizeSlider: false),
            new(1,  "星图连线", "preview-star.svg",          100,  new(7, 1, 1, 100, 0),    2, 12),
            new(2,  "星轨光环", "preview-orbit.svg",         150,  new(24, .8, 1, 80, .1),  6, 35),
            new(3,  "雪花飘落", "snow-crystal.png",          300,  new(32, .8, 1, 85, .2),  8, 48, HasWindSlider: true),
            new(5,  "落叶飘飘", "maple-red.png",             300,  new(16, .9, 1, 88, .4),  4, 26, HasWindSlider: true),
            new(7,  "樱花飞舞", "sakura-pink.png",           300,  new(20, .9, 1, 88, .6),  4, 26, HasWindSlider: true),
            new(8,  "萤火微光", "firefly-lime.png",          150,  new(20, .7, 1, 90, 0),   6, 35, HasWindSlider: true),
            new(9,  "极光流光", "aurora-wave.png",           500,  new(24, .8, 1, 75, .2),  6, 35, HasCountSlider: false, HasSizeSlider: false),
            new(10, "细雨微澜", "rain-drop.png",             200,  new(34, 1.2, 1, 75, -.3), 8, 48, HasWindSlider: true),
            new(11, "流星划夜", "preview-meteor-streak.png", 500,  new(6, 1, 1, 92, 0),     2, 12),
            new(12, "流沙星河", "preview-stardust-river.svg", 300, new(28, 1, 1, 90, .2),   6, 35),
            new(13, "炽岩陨环", "preview-magma-ring.svg",    2000, new(26, 1, 1, 90, 0),    6, 35),
            new(14, "鎏金碎箔", "gold-flake.png",            300,  new(22, .8, 1, 86, .3),  6, 35, HasWindSlider: true),
            new(15, "赛博数雨", "preview-matrix.svg",        300,  new(18, 1, 1, 72, 0),    4, 26, HasWindSlider: true),
            new(16, "游鱼水纹", "fish-koi-0.png",            1000, new(9, .9, 1, 92, 0),    3, 16),
            new(17, "锦簇烟火", "preview-firework.svg",      260,  new(18, 1, 1, 90, 0),    4, 26),
            new(19, "引力旋涡", "preview-vortex.svg",        520,  new(24, 1, 1, 90, 0),    6, 35),
            new(20, "蝶舞花影", "butterfly.png",             600,  new(9, .85, 1, 94, 0),   3, 16),
            new(21, "纸鹤乘风", "origami.png",               640,  new(6, .85, 1, 93, .2),  2, 12, HasWindSlider: true),
            new(22, "棱镜光斑", "preview-prism.svg",         780,  new(12, .75, 1, 94, .3), 3, 16),
            new(23, "工笔锦鲤", "preview-fish3d.svg",        2000, new(11, 1, 1, 92, 0),    3, 16,
                HasCountSlider: false, HasSpeedSlider: false, HasSizeSlider: false,
                MinOpacity: 0, OpacityLabel: "水体浓度", ParameterSectionTitle: "锦鲤设置"),
            new(24, "霓虹声浪", "preview-music-wave.svg",    880,  new(18, 1, 1, 92, 0),    6, 28, HasWindSlider: true),
            new(25, "蔚蓝地球", "preview-earth3d.svg",       2000, new(8, 1, 1, 96, 0),     3, 16,
                HasCountSlider: false, ParameterSectionTitle: "地球设置", UsesCelestialLightHeading: true),
            new(26, "静谧月球", "preview-moon3d.svg",        2000, new(8, 1, 1, 96, 0),     3, 16,
                HasCountSlider: false, ParameterSectionTitle: "月球设置", UsesCelestialLightHeading: true),
        };

        private static readonly Dictionary<int, EffectDescriptor> byId = BuildIndex();

        private static Dictionary<int, EffectDescriptor> BuildIndex()
        {
            var map = new Dictionary<int, EffectDescriptor>(all.Length);
            foreach (var item in all) map.Add(item.Id, item);
            return map;
        }

        internal static IReadOnlyList<EffectDescriptor> All => all;

        internal static bool TryGet(int id, out EffectDescriptor descriptor) => byId.TryGetValue(id, out descriptor!);

        internal static EffectDescriptor Get(int id) =>
            byId.TryGetValue(id, out var descriptor) ? descriptor : throw new ArgumentOutOfRangeException(nameof(id));

        internal static int TryGetPrice(int id) => byId.TryGetValue(id, out var d) ? d.Price : 0;

        internal static int GetPrice(int id) =>
            TryGetPrice(id) is > 0 and var price ? price : throw new ArgumentOutOfRangeException(nameof(id));

        internal static EffectParameters GetDefaults(int id) =>
            id == 18 ? new(6, .8, 1, 85, .1) :
            id > 0 && byId.TryGetValue(id, out var d) ? d.Defaults : throw new ArgumentOutOfRangeException(nameof(id));

        internal static (int Min, int Max) GetCountRange(int id) =>
            byId.TryGetValue(id, out var d) ? (d.MinCount, d.MaxCount) : (6, 35);

        internal static int GetMinOpacity(int id) =>
            byId.TryGetValue(id, out var d) ? d.MinOpacity : 20;

        internal static bool UsesCelestialLightHeading(int id) =>
            byId.TryGetValue(id, out var d) && d.UsesCelestialLightHeading;
    }
}

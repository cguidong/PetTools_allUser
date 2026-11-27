using System;
using Microsoft.UI.Xaml;

namespace OffWorkWidget.WinUI;

internal static class ResourceDictionaryExtensions
{
    // WinUI resource dictionaries can reject an indexer write to an existing key
    // with E_DO_RESOURCE_KEYCONFLICT, including deferred template lookups. Remove
    // the local entry before adding its replacement; leave identical values alone.
    internal static void SetResource(this ResourceDictionary resources, object key, object value)
    {
        bool exists = false;
        foreach (var entry in resources)
        {
            if (!Equals(entry.Key, key)) continue;
            if (ReferenceEquals(entry.Value, value) || Equals(entry.Value, value)) return;
            exists = true;
            break;
        }
        if (exists) resources.Remove(key);
        // IDictionary.Add rejects keys found through merged/theme dictionaries,
        // even when no local entry exists. Insert via the indexer to shadow them.
        resources[key] = value;
    }
}

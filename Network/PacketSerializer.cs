using System;
using System.Collections.Concurrent;
using System.IO;
using System.Xml.Serialization;
using UnityEngine;

namespace RuinaSimpleCoop.Network
{
    /// <summary>
    /// Reliable managed XML serializer for network packets and local profiles.
    /// Avoids Unity's JsonUtility limitation where nested List&lt;CustomClass&gt; fields
    /// in dynamically loaded Mod DLLs are silently dropped during serialization.
    /// </summary>
    public static class PacketSerializer
    {
        private static readonly ConcurrentDictionary<Type, XmlSerializer> Cache =
            new ConcurrentDictionary<Type, XmlSerializer>();

        private static XmlSerializer GetSerializer(Type type)
        {
            return Cache.GetOrAdd(type, t => new XmlSerializer(t));
        }

        public static string Serialize<T>(T obj)
        {
            if (obj == null) return "";
            try
            {
                var serializer = GetSerializer(typeof(T));
                using (var sw = new StringWriter())
                {
                    serializer.Serialize(sw, obj);
                    return sw.ToString();
                }
            }
            catch (Exception ex)
            {
                Debug.LogError($"[RuinaSimpleCoop] PacketSerializer.Serialize<{typeof(T).Name}> error: {ex}");
                return "";
            }
        }

        public static T Deserialize<T>(string payload) where T : class
        {
            if (string.IsNullOrWhiteSpace(payload)) return null;
            try
            {
                // Trim leading whitespace; fallback to JsonUtility only if legacy JSON payload
                string trimmed = payload.TrimStart();
                if (trimmed.StartsWith("{"))
                {
                    return JsonUtility.FromJson<T>(payload);
                }

                var serializer = GetSerializer(typeof(T));
                using (var sr = new StringReader(payload))
                {
                    return serializer.Deserialize(sr) as T;
                }
            }
            catch (Exception ex)
            {
                Debug.LogError($"[RuinaSimpleCoop] PacketSerializer.Deserialize<{typeof(T).Name}> error: {ex}");
                return null;
            }
        }
    }
}

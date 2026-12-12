using Advanced_Combat_Tracker;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Linq.Expressions;
using System.Reflection;

namespace CharacterTracker
{
    internal sealed class FfxivAdapter
    {
        private object repository;
        private MethodInfo getCombatants, getPlayerId, getTerritoryId;
        private string lastError;
        private readonly Dictionary<Type, ActorReader> readers = new Dictionary<Type, ActorReader>();
        private readonly string[] kinds = new string[15];
        private string kindLanguage;

        public string LastError { get { return lastError; } }

        public bool Connect()
        {
            try {
                var item = ActGlobals.oFormActMain.ActPlugins.FirstOrDefault(p =>
                    p.pluginFile != null && p.pluginFile.Name.Equals("FFXIV_ACT_Plugin.dll", StringComparison.OrdinalIgnoreCase));
                if (item == null || item.pluginObj == null) { lastError = Localization.T("error.ffxivDisabled"); return false; }
                var prop = item.pluginObj.GetType().GetProperty("DataRepository", BindingFlags.Public | BindingFlags.Instance);
                repository = prop == null ? null : prop.GetValue(item.pluginObj, null);
                if (repository == null) { lastError = Localization.T("error.repository"); return false; }
                var type = repository.GetType();
                getCombatants = type.GetMethod("GetCombatantList", Type.EmptyTypes);
                getPlayerId = type.GetMethod("GetCurrentPlayerID", Type.EmptyTypes);
                getTerritoryId = type.GetMethod("GetCurrentTerritoryID", Type.EmptyTypes);
                if (getCombatants == null || getPlayerId == null || getTerritoryId == null) {
                    lastError = Localization.T("error.api"); return false;
                }
                lastError = null;
                return true;
            } catch (Exception ex) { repository = null; lastError = ex.GetBaseException().Message; return false; }
        }

        public IReadOnlyList<ActorSnapshot> ReadActors(out uint playerId, out uint territoryId)
        {
            playerId = 0; territoryId = 0;
            if (repository == null && !Connect()) return new ActorSnapshot[0];
            try {
                playerId = ToUInt(getPlayerId.Invoke(repository, null));
                territoryId = ToUInt(getTerritoryId.Invoke(repository, null));
                var source = getCombatants.Invoke(repository, null) as IEnumerable;
                if (kindLanguage != Localization.Language) {
                    kindLanguage = Localization.Language;
                    Array.Clear(kinds, 0, kinds.Length);
                }
                var result = new List<ActorSnapshot>((source as ICollection)?.Count ?? 0);
                // The arrow and the two slower overlays can hold different frames.
                // Cache accessors, never live combatants or mutable snapshots.
                if (source != null) foreach (var actor in source) {
                    if (actor == null) continue;
                    Type type = actor.GetType();
                    ActorReader reader;
                    if (!readers.TryGetValue(type, out reader)) {
                        if (readers.Count >= 16) readers.Clear();
                        readers.Add(type, reader = new ActorReader(type));
                    }
                    result.Add(reader.Read(actor, playerId, kinds));
                }
                lastError = null;
                return result;
            } catch (Exception ex) {
                repository = null; lastError = ex.GetBaseException().Message; return new ActorSnapshot[0];
            }
        }

        // Resolve ACT version aliases once per runtime type. Common strongly typed
        // members avoid boxing. Alternate numeric types retain Convert semantics.
        private sealed class ActorReader
        {
            private readonly Func<object, int> type, job;
            private readonly Func<object, uint> id, hp, maxHp, owner, target;
            private readonly Func<object, float> x, y, z, heading;
            private readonly Func<object, string> name;

            internal ActorReader(Type source)
            {
                type = Bind(source, ToInt, "Type", "ObjectKind");
                id = Bind(source, ToUInt, "ID", "ObjectID");
                name = Bind(source, v => Convert.ToString(v, CultureInfo.CurrentCulture), "Name");
                job = Bind(source, ToInt, "Job", "ClassJob");
                x = Bind(source, ToFloat, "PosX", "PositionX", "X");
                y = Bind(source, ToFloat, "PosY", "PositionY", "Y");
                z = Bind(source, ToFloat, "PosZ", "PositionZ", "Z");
                heading = Bind(source, ToFloat, "Heading", "Rotation");
                hp = Bind(source, ToUInt, "CurrentHP");
                maxHp = Bind(source, ToUInt, "MaxHP");
                owner = Bind(source, ToUInt, "OwnerID");
                target = Bind(source, ToUInt, "TargetID");
            }

            internal ActorSnapshot Read(object actor, uint playerId, string[] kinds)
            {
                int t = type(actor);
                uint actorId = id(actor);
                string kind = t > 0 && t < kinds.Length
                    ? kinds[t] ?? (kinds[t] = TrackingMath.KindName(t)) : TrackingMath.KindName(t);
                return new ActorSnapshot {
                    Id = actorId, Name = name(actor) ?? "", Type = t, Kind = kind, Job = job(actor),
                    X = x(actor), Y = y(actor), Z = z(actor), Heading = heading(actor),
                    CurrentHp = hp(actor), MaxHp = maxHp(actor), OwnerId = owner(actor),
                    TargetId = target(actor), IsPlayer = actorId == playerId
                };
            }

            private static Func<object, T> Bind<T>(Type source, Func<object, T> convert, params string[] names)
            {
                const BindingFlags flags = BindingFlags.Public | BindingFlags.Instance | BindingFlags.IgnoreCase;
                var getters = new List<Func<object, T>>();
                foreach (string alias in names) {
                    var prop = source.GetProperty(alias, flags);
                    if (prop != null && prop.CanRead && prop.GetIndexParameters().Length == 0)
                        getters.Add(Getter(source, prop, convert));
                    var field = source.GetField(alias, flags);
                    if (field != null) getters.Add(Getter(source, field, convert));
                }
                return actor => {
                    // Preserve property-before-field and fallback on throwing getters.
                    for (int i = 0; i < getters.Count; i++) {
                        try { return getters[i](actor); } catch (Exception) { }
                    }
                    return default(T);
                };
            }

            private static Func<object, T> Getter<T>(Type source, MemberInfo member, Func<object, T> convert)
            {
                try {
                    var actor = Expression.Parameter(typeof(object));
                    Expression value = Expression.MakeMemberAccess(Expression.Convert(actor, source), member);
                    if (value.Type != typeof(T))
                        value = Expression.Invoke(Expression.Constant(convert), Expression.Convert(value, typeof(object)));
                    return Expression.Lambda<Func<object, T>>(value, actor).Compile();
                } catch (Exception) {
                    // Hosts without dynamic compilation still reuse resolved metadata.
                    var property = member as PropertyInfo;
                    if (property != null) return actor => convert(property.GetValue(actor, null));
                    return actor => convert(((FieldInfo)member).GetValue(actor));
                }
            }
        }

        private static uint ToUInt(object value) { try { return System.Convert.ToUInt32(value, CultureInfo.InvariantCulture); } catch { return 0; } }
        private static int ToInt(object value) { try { return System.Convert.ToInt32(value, CultureInfo.InvariantCulture); } catch { return 0; } }
        private static float ToFloat(object value) { try { return System.Convert.ToSingle(value, CultureInfo.InvariantCulture); } catch { return 0; } }
    }
}

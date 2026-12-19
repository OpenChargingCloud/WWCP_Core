/*
 * Copyright (c) 2014-2026 GraphDefined GmbH <achim.friedland@graphdefined.com>
 * This file is part of WWCP Core <https://github.com/OpenChargingCloud/WWCP_Core>
 *
 * Licensed under the Affero GPL license, Version 3.0 (the "License");
 * you may not use this file except in compliance with the License.
 * You may obtain a copy of the License at
 *
 *     http://www.gnu.org/licenses/agpl.html
 *
 * Unless required by applicable law or agreed to in writing, software
 * distributed under the License is distributed on an "AS IS" BASIS,
 * WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied.
 * See the License for the specific language governing permissions and
 * limitations under the License.
 */

#region Usings

using System.Diagnostics.CodeAnalysis;
using System.Text.RegularExpressions;

using Newtonsoft.Json.Linq;

using org.GraphDefined.Vanaheimr.Illias;
using org.GraphDefined.Vanaheimr.MetrologicalCBOR;

#endregion

namespace cloud.charging.open.protocols.WWCP.ChargingTickets
{

    /// <summary>
    /// The kind of current a charge with a ticket may take.
    /// </summary>
    public enum TicketCurrent
    {

        /// <summary>Alternating current: every connector of the EVSE is AC_1_PHASE, AC_2_PHASE, AC_2_PHASE_SPLIT or AC_3_PHASE.</summary>
        AC,

        /// <summary>Direct current: every connector of the EVSE is DC.</summary>
        DC

    }


    /// <summary>
    /// Where a charge with a ticket may be made - the "conditions" of a
    /// charging ticket of version 2: of one kind of current, in some
    /// countries, with some charge point operators, at some EVSEs. Each that
    /// is given has to hold, and of a list one entry; a condition not given
    /// holds everywhere.
    /// </summary>
    /// <remarks>
    /// <para>
    /// In a ticket, a CBOR map with text keys:
    /// </para>
    /// <code>
    /// "conditions": {
    ///   "current":    "AC",                 ; or "DC"
    ///   "countries":  [ "DE", "AT" ],       ; ISO 3166-1 alpha-2, of the location
    ///   "cpos":       [ "DE*GEF" ],         ; country code and party id of the CPO
    ///   "evses":      [ "DE*GEF*E2*1" ]     ; EVSE ids
    /// }
    /// </code>
    /// <para>
    /// Whoever decides on a start - this EMSP, a CSMS, a station - and does
    /// not know a condition, or can not tell whether it holds, does not
    /// charge: a condition is a promise of the EMSP's not to pay elsewhere.
    /// So a ticket that names a condition this EMSP does not know is not
    /// signed.
    /// </para>
    /// <para>
    /// The same record is what the operator of this EMSP asks of the tickets
    /// of every driver or of one: a ticket then has to name each such
    /// condition, and no more than it allows (<see cref="WhyNotWithin"/>).
    /// </para>
    /// </remarks>
    /// <param name="Current">The kind of current, or null.</param>
    /// <param name="Countries">The countries of the location, or null.</param>
    /// <param name="CPOs">The charge point operators, as "DE*GEF", or null.</param>
    /// <param name="EVSEs">The EVSEs, by their ids, or null.</param>
    public sealed partial record TicketConditions(TicketCurrent?          Current    = null,
                                                  IReadOnlyList<String>?  Countries  = null,
                                                  IReadOnlyList<String>?  CPOs       = null,
                                                  IReadOnlyList<String>?  EVSEs      = null)
    {

        #region Data

        /// <summary>The most entries a list of a condition may have.</summary>
        public const Int32 MostEntries = 32;

        /// <summary>The names of the conditions this EMSP knows, as a ticket writes them.</summary>
        public static readonly IReadOnlyList<String> Known = [ "current", "countries", "cpos", "evses" ];

        [GeneratedRegex("^[A-Z]{2}$")]
        private static partial Regex CountryPattern();

        [GeneratedRegex(@"^[A-Z]{2}\*[A-Z0-9]{3}$")]
        private static partial Regex CPOPattern();

        [GeneratedRegex(@"^[A-Z]{2}\*?[A-Z0-9]{3}\*?E[A-Z0-9][A-Z0-9*]{0,30}$")]
        private static partial Regex EVSEPattern();

        /// <summary>The OCPI power types of alternating current.</summary>
        private static readonly IReadOnlySet<String> ACPowerTypes = new HashSet<String> { "AC_1_PHASE", "AC_2_PHASE", "AC_2_PHASE_SPLIT", "AC_3_PHASE" };

        #endregion

        #region Properties

        /// <summary>Whether no condition is given.</summary>
        public Boolean IsEmpty
            => Current is null && Countries is null && CPOs is null && EVSEs is null;

        #endregion


        #region Over(Fallback)

        /// <summary>
        /// These conditions, and where one is not given, the fallback's.
        /// </summary>
        public TicketConditions Over(TicketConditions? Fallback)

            => new (Current    ?? Fallback?.Current,
                    Countries  ?? Fallback?.Countries,
                    CPOs       ?? Fallback?.CPOs,
                    EVSEs      ?? Fallback?.EVSEs);

        #endregion


        #region WhyNotWithin(Required)

        /// <summary>
        /// Why a ticket with these conditions is not within what the operator
        /// asks of it - or null: each condition asked for named, of the same
        /// current, and every entry of a list one the operator allows.
        /// </summary>
        /// <param name="Required">What the operator asks of the tickets of the account.</param>
        public String? WhyNotWithin(TicketConditions Required)
        {

            if (Required.Current is TicketCurrent current && Current != current)
                return $"The tickets of this account charge with {current} alone: say \"current\": \"{current}\".";

            if (WhyNotAmong(Countries, Required.Countries, "countries", "in") is String countries)
                return countries;

            if (WhyNotAmong(CPOs,      Required.CPOs,      "cpos",      "with") is String cpos)
                return cpos;

            if (WhyNotAmong(EVSEs,     Required.EVSEs,     "evses",     "at") is String evses)
                return evses;

            return null;

        }

        private static String? WhyNotAmong(IReadOnlyList<String>?  Named,
                                           IReadOnlyList<String>?  Allowed,
                                           String                  Name,
                                           String                  Preposition)
        {

            if (Allowed is null)
                return null;

            var allowed = String.Join(", ", Allowed);

            if (Named is null)
                return $"The tickets of this account charge {Preposition} {allowed} alone: name them in \"{Name}\".";

            var beyond = Named.Where(entry => !Allowed.Any(one => Even(one) == Even(entry))).ToArray();

            if (beyond.Length > 0)
                return $"The tickets of this account charge {Preposition} {allowed} alone, and not {Preposition} {String.Join(", ", beyond)}.";

            return null;

        }

        #endregion

        #region WhyNotHeldAt(Country, CPO, EVSE, PowerTypes)

        /// <summary>
        /// Why these conditions do not hold at the given EVSE - or null, where
        /// each holds. What can not be told does not hold: an EVSE without
        /// connectors is of no known current, a location without a country in
        /// no known country.
        /// </summary>
        /// <param name="Country">The country of the location, ISO 3166-1 alpha-2, or null.</param>
        /// <param name="CPO">The CPO, as "DE*GEF".</param>
        /// <param name="EVSE">The EVSE's id.</param>
        /// <param name="PowerTypes">The OCPI power types of its connectors.</param>
        public String? WhyNotHeldAt(String?               Country,
                                    String                CPO,
                                    String                EVSE,
                                    IEnumerable<String>   PowerTypes)
        {

            if (Current is TicketCurrent current)
            {

                var types = PowerTypes.ToArray();

                var held  = types.Length > 0 &&
                            types.All(type => current == TicketCurrent.AC
                                                  ? ACPowerTypes.Contains(type)
                                                  : type == "DC");

                if (!held)
                    return types.Length == 0
                               ? $"The ticket charges with {current} alone, and of the EVSE '{EVSE}' no connector is known."
                               : $"The ticket charges with {current} alone, and the EVSE '{EVSE}' has connectors of {String.Join(", ", types.Distinct())}.";

            }

            if (Countries is not null && (Country is null || !Countries.Contains(Country)))
                return $"The ticket charges in {String.Join(", ", Countries)} alone, and the EVSE '{EVSE}' is {(Country is null ? "in no country its CPO named" : $"in {Country}")}.";

            if (CPOs is not null && !CPOs.Any(one => Even(one) == Even(CPO)))
                return $"The ticket charges with {String.Join(", ", CPOs)} alone, and the EVSE '{EVSE}' is {CPO}'s.";

            if (EVSEs is not null && !EVSEs.Any(one => Even(one) == Even(EVSE)))
                return $"The ticket charges at {String.Join(", ", EVSEs)} alone, and not at '{EVSE}'.";

            return null;

        }

        #endregion


        #region ToCBOR()

        /// <summary>
        /// The conditions as the CBOR map of a ticket: only those given.
        /// </summary>
        public CBORValue ToCBOR()
        {

            var map = new List<KeyValuePair<CBORValue, CBORValue>>();

            if (Current   is TicketCurrent current)  map.Add(new ("current",   current.ToString()));
            if (Countries is not null)               map.Add(new ("countries", TextArray(Countries)));
            if (CPOs      is not null)               map.Add(new ("cpos",      TextArray(CPOs)));
            if (EVSEs     is not null)               map.Add(new ("evses",     TextArray(EVSEs)));

            return CBORValue.FromMap(map);

            static CBORValue TextArray(IEnumerable<String> Entries)
                => CBORValue.FromArray([.. Entries.Select(CBORValue.FromText)]);

        }

        #endregion

        #region (static) TryReadCBOR(Value, out Conditions, out Error)

        /// <summary>
        /// The conditions of a ticket. A condition this EMSP does not know is
        /// refused: whoever does not know a condition does not charge.
        /// </summary>
        public static Boolean TryReadCBOR(CBORValue                                 Value,
                                          [NotNullWhen(true)]  out TicketConditions? Conditions,
                                          [NotNullWhen(false)] out String?           Error)
        {

            Conditions = null;

            TicketCurrent?  current    = null;
            String[]?       countries  = null;
            String[]?       cpos       = null;
            String[]?       evses      = null;

            var map = Value.AsMap();

            if (map.Count == 0)
            {
                Error = "A ticket's \"conditions\" name one condition at least - or are left out.";
                return false;
            }

            foreach (var (name, value) in map)
            {

                if (!name.TryGetText(out var text))
                {
                    Error = "A ticket's conditions are named by text.";
                    return false;
                }

                switch (text)
                {

                    case "current":
                        if (!TryCurrent(value.AsText(), out current, out Error))
                            return false;
                        break;

                    case "countries":
                        if (!TryList([.. value.AsArray().Select(entry => entry.AsText())], "countries", out countries, out Error))
                            return false;
                        break;

                    case "cpos":
                        if (!TryList([.. value.AsArray().Select(entry => entry.AsText())], "cpos", out cpos, out Error))
                            return false;
                        break;

                    case "evses":
                        if (!TryList([.. value.AsArray().Select(entry => entry.AsText())], "evses", out evses, out Error))
                            return false;
                        break;

                    default:
                        Error = $"The ticket names a condition this EMSP does not know: \"{text}\". Whoever does not know a condition does not charge, so it is not signed.";
                        return false;

                }

            }

            Conditions  = new TicketConditions(current, countries, cpos, evses);
            Error       = null;
            return true;

        }

        #endregion

        #region ToJSON()

        /// <summary>
        /// The conditions as JSON - the configuration's, an account's, and
        /// those of a ticket in its record: only those given.
        /// </summary>
        public JObject ToJSON()
        {

            var json = new JObject();

            if (Current   is TicketCurrent current)  json.Add("current",   current.ToString());
            if (Countries is not null)               json.Add("countries", new JArray(Countries));
            if (CPOs      is not null)               json.Add("cpos",      new JArray(CPOs));
            if (EVSEs     is not null)               json.Add("evses",     new JArray(EVSEs));

            return json;

        }

        #endregion

        #region (static) TryParse(JSON, Path, out Conditions, out Error)

        /// <summary>
        /// Conditions as JSON - {"current", "countries", "cpos", "evses"},
        /// each optional, null as not given. A name this EMSP does not know is
        /// refused, as in a ticket.
        /// </summary>
        /// <param name="JSON">The JSON object.</param>
        /// <param name="Path">Where it is, for an error: "contracts.ticketConditions".</param>
        public static Boolean TryParse(JObject                                   JSON,
                                       String                                    Path,
                                       [NotNullWhen(true)]  out TicketConditions? Conditions,
                                       [NotNullWhen(false)] out String?           Error)
        {

            Conditions = null;

            TicketCurrent?  current    = null;
            String[]?       countries  = null;
            String[]?       cpos       = null;
            String[]?       evses      = null;

            foreach (var (name, token) in JSON)
            {

                if (token is null || token.Type == JTokenType.Null)
                    continue;

                switch (name)
                {

                    case "current":
                        if (token.Type != JTokenType.String || !TryCurrent(token.Value<String>()!, out current, out Error))
                        {
                            Error = $"'{Path}.current' is \"AC\" or \"DC\".";
                            return false;
                        }
                        break;

                    case "countries":
                    case "cpos":
                    case "evses":

                        if (token is not JArray array || array.Any(entry => entry.Type != JTokenType.String))
                        {
                            Error = $"'{Path}.{name}' is a list of texts.";
                            return false;
                        }

                        if (!TryList([.. array.Select(entry => entry.Value<String>()!)], name, out var list, out Error))
                        {
                            Error = $"'{Path}.{name}': {Error}";
                            return false;
                        }

                        switch (name)
                        {
                            case "countries": countries = list; break;
                            case "cpos":      cpos      = list; break;
                            default:          evses     = list; break;
                        }

                        break;

                    default:
                        Error = $"'{Path}' names a condition this EMSP does not know: '{name}'. It knows {String.Join(", ", Known)}.";
                        return false;

                }

            }

            Conditions  = new TicketConditions(current, countries, cpos, evses);
            Error       = null;
            return true;

        }

        #endregion


        #region (private static) TryCurrent(Text, out Current, out Error)

        private static Boolean TryCurrent(String                             Text,
                                          out TicketCurrent?                 Current,
                                          [NotNullWhen(false)] out String?   Error)
        {

            Current = Text switch {
                          "AC" => TicketCurrent.AC,
                          "DC" => TicketCurrent.DC,
                          _    => null
                      };

            Error   = Current is null
                          ? $"A ticket's \"current\" is \"AC\" or \"DC\", not \"{Text}\"."
                          : null;

            return Current is not null;

        }

        #endregion

        #region (private static) TryList(Entries, Name, out List, out Error)

        /// <summary>
        /// A list of a condition: one entry at least, 32 at the most, none
        /// twice, each written as the condition asks - upper case, as signed.
        /// </summary>
        private static Boolean TryList(String[]                           Entries,
                                       String                             Name,
                                       [NotNullWhen(true)]  out String[]? List,
                                       [NotNullWhen(false)] out String?   Error)
        {

            List = null;

            if (Entries.Length == 0 || Entries.Length > MostEntries)
            {
                Error = $"A ticket's \"{Name}\" names one at least and {MostEntries} at the most - or is left out.";
                return false;
            }

            var (pattern, what) = Name switch {
                                      "countries" => (CountryPattern(), "a country is two upper-case letters of ISO 3166-1: \"DE\""),
                                      "cpos"      => (CPOPattern(),     "a CPO is its country code and party id: \"DE*GEF\""),
                                      _           => (EVSEPattern(),    "an EVSE is its id, upper case: \"DE*GEF*E2*1\"")
                                  };

            if (Entries.FirstOrDefault(entry => !pattern.IsMatch(entry)) is String wrong)
            {
                Error = $"\"{wrong}\" is none of a ticket's \"{Name}\": {what}.";
                return false;
            }

            if (Entries.Select(Even).Distinct().Count() != Entries.Length)
            {
                Error = $"A ticket's \"{Name}\" names none twice.";
                return false;
            }

            List  = Entries;
            Error = null;
            return true;

        }

        #endregion

        #region (internal static) Even(Text)

        /// <summary>An id as it is compared: without '*', '-' and blanks, upper case.
        /// A station offline compares its own EVSEs with a start request's the same way.</summary>
        internal static String Even(String Text)
            => Text.Replace("*", "").Replace("-", "").Replace(" ", "").ToUpperInvariant();

        #endregion

    }

}

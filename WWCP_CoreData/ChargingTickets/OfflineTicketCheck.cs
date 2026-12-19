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
using System.Security.Cryptography;

using org.GraphDefined.Vanaheimr.Illias;
using org.GraphDefined.Vanaheimr.COSE;
using org.GraphDefined.Vanaheimr.MetrologicalCBOR;

#endregion

namespace cloud.charging.open.protocols.WWCP.ChargingTickets
{

    #region TicketRefusal

    /// <summary>
    /// Why a station offline started no charge on a ticket: the reasons its
    /// answer names (white paper "Charging Tickets", section 10.7).
    /// </summary>
    public enum TicketRefusal
    {

        /// <summary>The station holds no status list of the ticket's EMSP that is not over.</summary>
        NoStatusList,

        /// <summary>The ticket is signed by no ticket issuer the station holds of its EMSP, or by one whose certificate is over.</summary>
        UnknownIssuer,

        /// <summary>A signature is not what it has to be: the issuer's, the ticket key's, or the start request's - or the ticket is no ticket as section 3 says.</summary>
        BadSignature,

        /// <summary>The ticket is not good now.</summary>
        NotValidNow,

        /// <summary>The ticket is on the status list: it was taken back.</summary>
        Revoked,

        /// <summary>The station started on the ticket before: one ticket, one charge.</summary>
        AlreadyUsed,

        /// <summary>The ticket has neither a limit of energy nor one of time.</summary>
        NoLimits,

        /// <summary>A condition of the ticket does not hold at this EVSE.</summary>
        ConditionNotMet,

        /// <summary>The start request is no start request of version 2 for this ticket and one of the station's EVSEs.</summary>
        BadStartRequest,

        /// <summary>The start request does not carry the challenge the station just gave.</summary>
        BadChallenge,

        /// <summary>Anything else.</summary>
        Unknown

    }

    #endregion

    #region StationTicketLimits

    /// <summary>
    /// What a charge on a ticket may take: the most power, the longest time,
    /// the most energy - each optional.
    /// </summary>
    /// <param name="KW">The most power, in kW, or null.</param>
    /// <param name="Minutes">The longest time, in minutes, or null.</param>
    /// <param name="KWh">The most energy, in kWh, or null.</param>
    public sealed record StationTicketLimits(Decimal?  KW       = null,
                                      UInt32?   Minutes  = null,
                                      Decimal?  KWh      = null)
    {

        /// <summary>Whether it limits nothing.</summary>
        public Boolean IsEmpty
            => KW is null && Minutes is null && KWh is null;

        /// <summary>
        /// The lower of these limits and the given ones, each by itself: what
        /// a station holds a ticket to where its operator takes less of an EMSP
        /// (section 10.8, step 5). A limit only one of the two has is kept.
        /// </summary>
        public StationTicketLimits NarrowedTo(StationTicketLimits? Other)

            => Other is null
                   ? this
                   : new (Lower(KW,      Other.KW),
                          Lower(Minutes, Other.Minutes),
                          Lower(KWh,     Other.KWh));

        private static T? Lower<T>(T? A, T? B) where T : struct, IComparable<T>
            => A is T a && B is T b
                   ? (a.CompareTo(b) <= 0 ? a : b)
                   : A ?? B;

        public override String ToString()
            => IsEmpty
                   ? "no limits"
                   : String.Join(", ", new[] {
                                           KW      is Decimal kW      ? $"{kW} kW"           : null,
                                           Minutes is UInt32  minutes ? $"{minutes} minutes" : null,
                                           KWh     is Decimal kWh     ? $"{kWh} kWh"         : null
                                       }.Where(text => text is not null));

    }

    #endregion

    #region OfflineTicketEVSE

    /// <summary>
    /// One of the station's EVSEs, as a ticket's conditions are held to it.
    /// </summary>
    /// <param name="Id">Its id, as the roaming network names it: "DE*GEF*E2*1".</param>
    /// <param name="PowerTypes">The OCPI power types of its connectors: "AC_3_PHASE", "DC", ...</param>
    public sealed record OfflineTicketEVSE(String                Id,
                                           IReadOnlyList<String> PowerTypes);

    #endregion

    #region IOfflineTicketHolder

    /// <summary>
    /// What a station offline holds to decide on a ticket by itself (section
    /// 10.4): who it is, its EVSEs, the issuers and the status list of every
    /// EMSP whose tickets it starts on, the tickets it started on, and what
    /// its operator takes of each EMSP.
    /// </summary>
    public interface IOfflineTicketHolder
    {

        /// <summary>The station's CPO, as its party: "DE*GEF".</summary>
        String                                CPO              { get; }

        /// <summary>The country of the station's location, ISO 3166-1 alpha-2, or null where it is not told.</summary>
        String?                               Country          { get; }

        /// <summary>The station's EVSEs.</summary>
        IEnumerable<OfflineTicketEVSE>        EVSEs            { get; }

        /// <summary>The ticket issuers the station holds of the given EMSP.</summary>
        IEnumerable<TicketIssuerCertificate>  IssuersOf        (String  EMSP);

        /// <summary>The status list of the given EMSP the station holds - the one of the latest "iat" it was given -, or null.</summary>
        TicketStatusList?                     StatusListOf     (String  EMSP);

        /// <summary>Whether the station started on the ticket of the given id before, and the ticket is not over.</summary>
        Boolean                               WasStartedOn     (Byte[]  TicketId);

        /// <summary>What the station's operator takes of the given EMSP's tickets at the most, or null for whatever a ticket says.</summary>
        StationTicketLimits?                         LimitsOf         (String  EMSP);

    }

    #endregion

    #region OfflineTicketDecision

    /// <summary>
    /// What a station offline decided on a ticket: started, with the ticket,
    /// the start request, the EVSE and the limits it holds the charge to - or
    /// refused, and why.
    /// </summary>
    public sealed class OfflineTicketDecision
    {

        #region Properties

        /// <summary>Whether the charge may be started.</summary>
        [MemberNotNullWhen(true,  nameof(Ticket), nameof(StartRequest), nameof(EVSE), nameof(Limits))]
        [MemberNotNullWhen(false, nameof(Reason), nameof(Why))]
        public Boolean            Started        { get; }

        /// <summary>Why not, as the answer to the app names it.</summary>
        public TicketRefusal?     Reason         { get; }

        /// <summary>Why not, in words: for the log, not for the app.</summary>
        public String?            Why            { get; }

        /// <summary>The ticket, as far as it was read.</summary>
        public ChargingTicket?    Ticket         { get; }

        /// <summary>The start request, as far as it was read.</summary>
        public TicketRequest?     StartRequest   { get; }

        /// <summary>The station's EVSE the start request names, as the station names it.</summary>
        public String?            EVSE           { get; }

        /// <summary>The limits the charge is held to: the ticket's, narrowed to the operator's.</summary>
        public StationTicketLimits?      Limits         { get; }

        /// <summary>The time the decision was made at: the station's clock, never before the "iat" of the status list it held.</summary>
        public DateTimeOffset     Now            { get; }

        /// <summary>The idToken of the transaction under OCPP 2.1: the ticket's id as 32 hexadecimal characters, lower case.</summary>
        public String?            IdToken
            => Ticket is not null ? OfflineTicketCheck.IdTokenOf(Ticket.Id) : null;

        /// <summary>The idTag of the transaction under OCPP 1.6: the first 20 of those characters.</summary>
        public String?            IdTag
            => Ticket is not null ? OfflineTicketCheck.IdTagOf(Ticket.Id) : null;

        #endregion

        #region Constructor(s)

        private OfflineTicketDecision(Boolean           Started,
                                      TicketRefusal?    Reason,
                                      String?           Why,
                                      ChargingTicket?   Ticket,
                                      TicketRequest?    StartRequest,
                                      String?           EVSE,
                                      StationTicketLimits?     Limits,
                                      DateTimeOffset    Now)
        {
            this.Started       = Started;
            this.Reason        = Reason;
            this.Why           = Why;
            this.Ticket        = Ticket;
            this.StartRequest  = StartRequest;
            this.EVSE          = EVSE;
            this.Limits        = Limits;
            this.Now           = Now;
        }

        internal static OfflineTicketDecision Start(ChargingTicket Ticket, TicketRequest StartRequest, String EVSE, StationTicketLimits Limits, DateTimeOffset Now)
            => new (true, null, null, Ticket, StartRequest, EVSE, Limits, Now);

        internal static OfflineTicketDecision Refuse(TicketRefusal Reason, String Why, ChargingTicket? Ticket, TicketRequest? StartRequest, DateTimeOffset Now)
            => new (false, Reason, Why, Ticket, StartRequest, null, null, Now);

        #endregion

        #region ToAnswer()

        /// <summary>
        /// The station's answer to the app (section 10.7), unsigned:
        /// {"started": true}, or {"started": false, "reason": "..."}.
        /// </summary>
        public Byte[] ToAnswer()

            => (Started
                    ? CBORValue.FromMap([ new ("started", true) ])
                    : CBORValue.FromMap([ new ("started", false),
                                          new ("reason",  Reason.ToString()) ])
               ).ToByteArray();

        #endregion

        public override String ToString()
            => Started
                   ? $"started on {IdToken} at {EVSE}, held to {Limits}"
                   : $"refused: {Reason} - {Why}";

    }

    #endregion

    #region OfflineTicketCheck

    /// <summary>
    /// How a station decides on a ticket by itself, when it does not reach its
    /// CSMS or the phone does not reach the EMSP (white paper "Charging
    /// Tickets", section 10): the seven checks of section 10.8, and taking a
    /// status list it is given (section 10.3).
    /// </summary>
    /// <remarks>
    /// The cheap checks come first - the challenge, the list, the id, the
    /// limits -, the signatures last: nobody keeps a station busy with 9.3 KB
    /// of rubbish. What the station holds, and that it keeps on its disk the
    /// latest "iat" it was given, is the station's (section 10.4).
    /// </remarks>
    public static class OfflineTicketCheck
    {

        #region (static) IdTokenOf(Id) / IdTagOf(Id)

        /// <summary>The idToken of a transaction on a ticket under OCPP 2.1: its id as 32 hexadecimal characters, lower case.</summary>
        public static String IdTokenOf(Byte[] TicketId)
            => Convert.ToHexString(TicketId).ToLowerInvariant();

        /// <summary>The idTag of a transaction on a ticket under OCPP 1.6, a CiString20: the first 20 of those characters, 80 bits.</summary>
        public static String IdTagOf(Byte[] TicketId)
            => IdTokenOf(TicketId)[..20];

        #endregion

        #region (static) Check(Ticket, StartRequest, Challenge, Holder, Now)

        /// <summary>
        /// Whether a station offline starts a charge on the given ticket, asked
        /// for by the given start request, given the challenge it gave on this
        /// connection and what it holds.
        /// </summary>
        /// <param name="Ticket">The ticket, as the EMSP issued it: a COSE_Sign signed by the ticket's key and by a ticket issuer of the EMSP.</param>
        /// <param name="StartRequest">The start request of version 2: a COSE_Sign signed by the ticket's key alone.</param>
        /// <param name="Challenge">The 16 bytes the station gave as its challenge on this connection, or null where it gave none.</param>
        /// <param name="Holder">What the station holds.</param>
        /// <param name="Now">The station's clock.</param>
        public static OfflineTicketDecision Check(Byte[]                Ticket,
                                                  Byte[]                StartRequest,
                                                  Byte[]?               Challenge,
                                                  IOfflineTicketHolder  Holder,
                                                  DateTimeOffset        Now)
        {

            var now = Now;

            #region 7, in part: a start request of version 2, with the challenge just given

            if (!TicketRequest.TryParse(StartRequest, TicketRequest.StartType, TicketRequest.OfflineVersion, out var request, out var error))
                return OfflineTicketDecision.Refuse(TicketRefusal.BadStartRequest, error, null, null, now);

            if (Challenge is not { Length: TicketRequest.ChallengeLength } ||
                request.Challenge is null ||
                !CryptographicOperations.FixedTimeEquals(request.Challenge, Challenge))
            {
                return OfflineTicketDecision.Refuse(TicketRefusal.BadChallenge,
                                                    Challenge is null
                                                        ? "The station gave no challenge on this connection."
                                                        : "The start request does not carry the challenge the station just gave.",
                                                    null, request, now);
            }

            #endregion

            #region The ticket, read but not yet believed

            if (!COSESign.TryParse(Ticket, out var message, out var notCOSE) || message.Payload is null)
                return OfflineTicketDecision.Refuse(TicketRefusal.BadSignature,
                                                    $"The ticket is no COSE_Sign with its payload{(notCOSE is not null ? $": {notCOSE}" : ".")}",
                                                    null, request, now);

            if (message.ProtectedHeader.ContentType?.TryGetText(out var contentType) != true || contentType != ChargingTicket.ContentType)
                return OfflineTicketDecision.Refuse(TicketRefusal.BadSignature,
                                                    $"The body's protected header of a ticket says it is \"{ChargingTicket.ContentType}\".",
                                                    null, request, now);

            if (!ChargingTicket.TryDecode(message.Payload, out var ticket, out error))
                return OfflineTicketDecision.Refuse(TicketRefusal.BadSignature, error, null, request, now);

            #endregion

            #region 7, in part: this ticket, and one of the station's EVSEs

            if (!request.Ticket.AsSpan().SequenceEqual(SHA256.HashData(Ticket)))
                return OfflineTicketDecision.Refuse(TicketRefusal.BadStartRequest, "The start request names another ticket than the one it came with.", ticket, request, now);

            var evse = Holder.EVSEs.FirstOrDefault(one => TicketConditions.Even(one.Id) == TicketConditions.Even(request.EVSE!));

            if (evse is null)
                return OfflineTicketDecision.Refuse(TicketRefusal.BadStartRequest, $"The start request names the EVSE '{request.EVSE}', which is not one of this station's.", ticket, request, now);

            #endregion

            #region 1. A status list of the ticket's EMSP that is not over

            var list = Holder.StatusListOf(ticket.EMSP);

            if (list is null || list.EMSP != ticket.EMSP)
                return OfflineTicketDecision.Refuse(TicketRefusal.NoStatusList, $"This station holds no status list of {ticket.EMSP}.", ticket, request, now);

            // A clock that went back does not make a list young again.
            if (now < list.IssuedAt)
                now = list.IssuedAt;

            if (now >= list.NotAfter)
                return OfflineTicketDecision.Refuse(TicketRefusal.NoStatusList, $"The status list of {ticket.EMSP} this station holds is over since {list.NotAfter:yyyy-MM-dd HH:mm:ss} UTC.", ticket, request, now);

            #endregion

            #region 4. Not taken back, and not started on before

            if (list.IsRevoked(ticket.Id))
                return OfflineTicketDecision.Refuse(TicketRefusal.Revoked, $"The ticket {ticket.IdText} was taken back.", ticket, request, now);

            if (Holder.WasStartedOn(ticket.Id))
                return OfflineTicketDecision.Refuse(TicketRefusal.AlreadyUsed, $"This station started on the ticket {ticket.IdText} before: one ticket, one charge.", ticket, request, now);

            #endregion

            #region 5. Limits, narrowed to the operator's

            if (ticket.MaxKWh is null && ticket.MaxMinutes is null)
                return OfflineTicketDecision.Refuse(TicketRefusal.NoLimits, "The ticket has neither a limit of energy (kWh) nor one of time (minutes): it is not started offline.", ticket, request, now);

            var limits = new StationTicketLimits(ticket.MaxKW, ticket.MaxMinutes, ticket.MaxKWh).NarrowedTo(Holder.LimitsOf(ticket.EMSP));

            #endregion

            #region 3. Good now

            if (now < ticket.NotBefore || now >= ticket.NotAfter)
                return OfflineTicketDecision.Refuse(TicketRefusal.NotValidNow,
                                                    $"The ticket is good from {ticket.NotBefore:yyyy-MM-dd HH:mm:ss} until {ticket.NotAfter:yyyy-MM-dd HH:mm:ss} UTC, and it is {now:yyyy-MM-dd HH:mm:ss} UTC.",
                                                    ticket, request, now);

            #endregion

            #region 6. Its conditions hold at this EVSE

            if (ticket.Conditions?.WhyNotHeldAt(Holder.Country, Holder.CPO, evse.Id, evse.PowerTypes) is String notHeld)
                return OfflineTicketDecision.Refuse(TicketRefusal.ConditionNotMet, notHeld, ticket, request, now);

            #endregion

            #region 2. Signed by a ticket issuer of its EMSP, and by its own key

            if (message.Signatures.Count != 2)
                return OfflineTicketDecision.Refuse(TicketRefusal.BadSignature, "A ticket comes signed twice: by its own key, and by a ticket issuer of its EMSP.", ticket, request, now);

            var own     = message.Signatures.FirstOrDefault(signature => ChargingTicket.KeyIdOf(signature)?.SequenceEqual(ChargingTicket.TicketKeyId) == true);
            var issuers = message.Signatures.FirstOrDefault(signature => signature != own);

            if (own is null || issuers is null)
                return OfflineTicketDecision.Refuse(TicketRefusal.BadSignature, "A ticket comes signed twice: by its own key (kid \"ticket\"), and by a ticket issuer of its EMSP (kid: the SHA-256 of its certificate).", ticket, request, now);

            var kid     = ChargingTicket.KeyIdOf(issuers);
            var issuer  = kid is null
                              ? null
                              : Holder.IssuersOf(ticket.EMSP).FirstOrDefault(one => one.KeyId.AsSpan().SequenceEqual(kid));

            if (issuer is null)
                return OfflineTicketDecision.Refuse(TicketRefusal.UnknownIssuer, $"The ticket is signed by no ticket issuer this station holds of {ticket.EMSP}.", ticket, request, now);

            if (!issuer.IsValid(now))
                return OfflineTicketDecision.Refuse(TicketRefusal.UnknownIssuer, $"The certificate of the ticket issuer {issuer.Fingerprint} of {ticket.EMSP} is over since {issuer.NotAfter:yyyy-MM-dd HH:mm:ss} UTC.", ticket, request, now);

            if (!ChargingTicket.Verifies(issuer.PublicKey, message, issuers, issuer.Algorithm))
                return OfflineTicketDecision.Refuse(TicketRefusal.BadSignature, $"The ticket's signature is not by the ticket issuer {issuer.Fingerprint} of {ticket.EMSP} it names, with {issuer.Algorithm.Name}.", ticket, request, now);

            if (TicketAlgorithms.OfCOSEKey(ticket.Key) is not COSEAlgorithm ticketAlgorithm ||
                !ChargingTicket.Verifies(ticket.Key.ToPublicKey(), message, own, ticketAlgorithm))
                return OfflineTicketDecision.Refuse(TicketRefusal.BadSignature, "The ticket's own signature is not by its key.", ticket, request, now);

            #endregion

            #region 7, the rest: the start request signed by the ticket's key

            if (!request.IsSignedBy(ticket.Key))
                return OfflineTicketDecision.Refuse(TicketRefusal.BadSignature, "The start request is not signed by the ticket's key, and by nobody else.", ticket, request, now);

            #endregion

            return OfflineTicketDecision.Start(ticket, request, evse.Id, limits, now);

        }

        #endregion

        #region (static) TryAcceptStatusList(Message, EMSP, Issuers, Held, Now, out List, out Error)

        /// <summary>
        /// Whether a station takes a status list it is given (section 10.3):
        /// signed by a ticket issuer of that EMSP it holds whose certificate is
        /// not over, of that EMSP, and signed later than the list it holds.
        /// Once held, a list is believed until its "exp", though its issuer may
        /// have left the issuers' list since.
        /// </summary>
        /// <param name="Message">The status list: the COSE_Sign the EMSP signed, as it came.</param>
        /// <param name="EMSP">The EMSP it was given as the list of.</param>
        /// <param name="Issuers">The ticket issuers the station holds of that EMSP.</param>
        /// <param name="Held">The list of that EMSP the station holds, or null.</param>
        /// <param name="Now">The station's clock.</param>
        /// <param name="List">The list read.</param>
        /// <param name="Error">Why it is not taken.</param>
        public static Boolean TryAcceptStatusList(Byte[]                                      Message,
                                                  String                                      EMSP,
                                                  IEnumerable<TicketIssuerCertificate>        Issuers,
                                                  TicketStatusList?                           Held,
                                                  DateTimeOffset                              Now,
                                                  [NotNullWhen(true)]  out TicketStatusList?  List,
                                                  [NotNullWhen(false)] out String?            Error)
        {

            var believed = Issuers.Where(issuer => issuer.IsValid(Now)).ToArray();

            if (believed.Length == 0)
            {
                List   = null;
                Error  = $"This station holds no ticket issuer of {EMSP} whose certificate is not over: it believes no status list of {EMSP}.";
                return false;
            }

            if (!TicketStatusList.TryVerify(Message, TicketIssuerCertificate.AsVerifiers(believed), out List, out Error))
                return false;

            if (List.EMSP != EMSP)
            {
                Error  = $"The status list is {List.EMSP}'s, and was given as {EMSP}'s.";
                List   = null;
                return false;
            }

            if (Held is not null && List.IssuedAt <= Held.IssuedAt)
            {
                Error  = $"The status list of {EMSP} was signed at {List.IssuedAt:yyyy-MM-dd HH:mm:ss} UTC, and the one this station holds at {Held.IssuedAt:yyyy-MM-dd HH:mm:ss} UTC: only a later one replaces it.";
                List   = null;
                return false;
            }

            Error = null;
            return true;

        }

        #endregion

    }

    #endregion

}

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

using Org.BouncyCastle.Crypto;
using Org.BouncyCastle.X509;

using org.GraphDefined.Vanaheimr.Illias;
using org.GraphDefined.Vanaheimr.COSE;
using org.GraphDefined.Vanaheimr.MetrologicalCBOR;

#endregion

namespace cloud.charging.open.protocols.WWCP.ChargingTickets
{

    /// <summary>
    /// What a station answers the nonce of an app with before the app hands a
    /// ticket over (white paper "Charging Tickets", section 10.5): who the
    /// station is, which EVSEs are its own, when it said so, the app's nonce
    /// and a challenge of its own - a COSE_Sign1 by the station's key.
    /// </summary>
    /// <remarks>
    /// <code>
    /// COSE_Sign1, protected {1: alg, 33: x5chain - the station key's certificate up to the CPO's root}
    /// {
    ///   "typ":       "StationChallenge",
    ///   "v":         1,
    ///   "station":   "DE*GEF*S2",
    ///   "evses":     [ "DE*GEF*E2*1", "DE*GEF*E2*2" ],
    ///   "at":        1798765190,                ; the station's clock
    ///   "nonce":     h'the 16 bytes of the app',
    ///   "challenge": h'16 random bytes'
    /// }
    /// </code>
    /// <para>
    /// The station key is ES256. A station whose key has no certificate yet
    /// signs all the same, without "x5chain": the app decides what it makes of
    /// a challenge it cannot follow to a root, and the key identifier in the
    /// unprotected header says which key it was.
    /// </para>
    /// <para>
    /// The challenge is what the start request of version 2 carries back
    /// (section 10.6), and good once, for a minute at the most.
    /// </para>
    /// </remarks>
    public sealed class StationChallenge
    {

        #region Data

        /// <summary>What "typ" says.</summary>
        public const String  Type             = "StationChallenge";

        /// <summary>The version of the payload.</summary>
        public const Int32   Version          = 1;

        /// <summary>How long the app's nonce and the station's challenge are: 16 bytes each.</summary>
        public const Int32   Length           = TicketRequest.ChallengeLength;

        /// <summary>The one algorithm of a station key.</summary>
        public static readonly COSEAlgorithm  Algorithm  = COSEAlgorithm.ES256;

        #endregion

        #region Properties

        /// <summary>The COSE_Sign1, as it was made or read.</summary>
        public COSESign1              Message            { get; }

        /// <summary>The station, as the roaming network names it.</summary>
        public String                 Station            { get; }

        /// <summary>Its EVSEs, as the roaming network names them.</summary>
        public IReadOnlyList<String>  EVSEs              { get; }

        /// <summary>When the station said so, by its clock.</summary>
        public DateTimeOffset         At                 { get; }

        /// <summary>The app's nonce, 16 bytes.</summary>
        public Byte[]                 Nonce              { get; }

        /// <summary>The station's challenge, 16 bytes.</summary>
        public Byte[]                 Challenge          { get; }

        /// <summary>The station key's certificate up to the CPO's root, where the station has one: untrusted until verified.</summary>
        public COSECertificateChain?  CertificateChain
            => Message.CertificateChain;

        /// <summary>The key identifier of the unprotected header, if any.</summary>
        public Byte[]?                KeyIdentifier
            => Message.UnprotectedHeader.TryGet(COSEHeaderLabel.KeyIdentifier, out var kid) && kid.TryGetBytes(out var bytes)
                   ? bytes
                   : null;

        /// <summary>The bytes as they go over the air.</summary>
        public Byte[]                 Bytes
            => Message.ToByteArray();

        #endregion

        #region Constructor(s)

        private StationChallenge(COSESign1              Message,
                                 String                 Station,
                                 IReadOnlyList<String>  EVSEs,
                                 DateTimeOffset         At,
                                 Byte[]                 Nonce,
                                 Byte[]                 Challenge)
        {
            this.Message    = Message;
            this.Station    = Station;
            this.EVSEs      = EVSEs;
            this.At         = At;
            this.Nonce      = Nonce;
            this.Challenge  = Challenge;
        }

        #endregion


        #region (static) Sign(Station, EVSEs, At, Nonce, Challenge, PrivateKey, CertificateChain = null, KeyIdentifier = null)

        /// <summary>
        /// The challenge a station gives: signed with its key, with the chain
        /// of its certificate up to the CPO's root where it has one.
        /// </summary>
        /// <param name="Station">The station, as the roaming network names it.</param>
        /// <param name="EVSEs">Its EVSEs, as the roaming network names them.</param>
        /// <param name="At">When, by the station's clock.</param>
        /// <param name="Nonce">The app's nonce, 16 bytes.</param>
        /// <param name="Challenge">The station's challenge, 16 bytes.</param>
        /// <param name="PrivateKey">The station key: an ECDSA P-256 private key.</param>
        /// <param name="CertificateChain">Its certificate first, then the CAs above it; the root may be left out. Null or empty: none yet.</param>
        /// <param name="KeyIdentifier">Which key it is, in the unprotected header - for a key without a certificate.</param>
        public static StationChallenge Sign(String                         Station,
                                            IEnumerable<String>            EVSEs,
                                            DateTimeOffset                 At,
                                            Byte[]                         Nonce,
                                            Byte[]                         Challenge,
                                            AsymmetricKeyParameter         PrivateKey,
                                            IEnumerable<X509Certificate>?  CertificateChain   = null,
                                            Byte[]?                        KeyIdentifier      = null)
        {

            if (String.IsNullOrWhiteSpace(Station))
                throw new ArgumentException("A station challenge names its station.", nameof(Station));

            if (Nonce is not { Length: Length })
                throw new ArgumentException($"The app's nonce is {Length} bytes.", nameof(Nonce));

            if (Challenge is not { Length: Length })
                throw new ArgumentException($"The station's challenge is {Length} bytes.", nameof(Challenge));

            var evses     = EVSEs.Where(evse => !String.IsNullOrWhiteSpace(evse)).Select(evse => evse.Trim()).ToArray();
            var chain     = CertificateChain?.ToArray() ?? [];

            var payload   = CBORValue.FromMap([
                                new ("typ",        Type),
                                new ("v",          Version),
                                new ("station",    Station.Trim()),
                                new ("evses",      CBORValue.FromArray(evses.Select(CBORValue.FromText))),
                                new ("at",         At.ToUnixTimeSeconds()),
                                new ("nonce",      Nonce),
                                new ("challenge",  Challenge)
                            ]).ToByteArray();

            var header    = chain.Length > 0
                                ? new COSEHeaders((COSEHeaderLabel.Algorithm, Algorithm.ToCBOR()),
                                                  (COSEHeaderLabel.X5Chain,   new COSECertificateChain(chain).ToCBOR()))
                                : COSEHeaders.Create(Algorithm);

            var message   = COSESign1.Sign(payload,
                                           PrivateKey,
                                           header,
                                           KeyIdentifier is not null
                                               ? COSEHeaders.Create(null, KeyIdentifier)
                                               : null);

            return new StationChallenge(message,
                                        Station.Trim(),
                                        evses,
                                        DateTimeOffset.FromUnixTimeSeconds(At.ToUnixTimeSeconds()),
                                        Nonce,
                                        Challenge);

        }

        #endregion

        #region (static) TryParse(Bytes, out Challenge, out Error)

        /// <summary>
        /// A station challenge as an app gets it: a COSE_Sign1 of ES256 with
        /// its payload, of type "StationChallenge" and version 1, naming its
        /// station, a nonce and a challenge of 16 bytes each. Whose signature
        /// it is, is not asked here.
        /// </summary>
        public static Boolean TryParse(Byte[]                                      Bytes,
                                       [NotNullWhen(true)]  out StationChallenge?  Challenge,
                                       [NotNullWhen(false)] out String?            Error)
        {

            Challenge = null;

            if (!COSESign1.TryParse(Bytes, out var message, out var error))
            {
                Error = $"The station challenge is no COSE_Sign1: {error}";
                return false;
            }

            if (message.Payload is null)
            {
                Error = "A station challenge carries its payload: it is not detached.";
                return false;
            }

            if (message.ProtectedHeader.Algorithm != Algorithm)
            {
                Error = $"A station challenge is signed with {Algorithm.Name}, named in its protected header.";
                return false;
            }

            try
            {

                String?        type      = null;
                Int64?         version   = null;
                String?        station   = null;
                List<String>?  evses     = null;
                Int64?         at        = null;
                Byte[]?        nonce     = null;
                Byte[]?        challenge = null;

                foreach (var (name, value) in CBORValue.Parse(message.Payload).AsMap())
                {

                    if (!name.TryGetText(out var text))
                        continue;

                    switch (text)
                    {
                        case "typ":        type       = value.AsText();   break;
                        case "v":          version    = value.AsInt64();  break;
                        case "station":    station    = value.AsText();   break;
                        case "evses":      evses      = [.. value.AsArray().Select(evse => evse.AsText())]; break;
                        case "at":         at         = value.AsInt64();  break;
                        case "nonce":      nonce      = value.AsBytes();  break;
                        case "challenge":  challenge  = value.AsBytes();  break;
                    }

                }

                if (type != Type || version != Version)
                {
                    Error = $"It is no {Type} of version {Version}: \"typ\" has to say \"{Type}\" and \"v\" {Version}.";
                    return false;
                }

                if (String.IsNullOrWhiteSpace(station))
                {
                    Error = "A station challenge names its station in \"station\".";
                    return false;
                }

                if (at is null)
                {
                    Error = "A station challenge says when it was made, in \"at\".";
                    return false;
                }

                if (nonce is not { Length: Length })
                {
                    Error = $"A station challenge carries the app's \"nonce\", {Length} bytes.";
                    return false;
                }

                if (challenge is not { Length: Length })
                {
                    Error = $"A station challenge carries its \"challenge\", {Length} bytes.";
                    return false;
                }

                Challenge = new StationChallenge(message,
                                                 station.Trim(),
                                                 evses ?? [],
                                                 DateTimeOffset.FromUnixTimeSeconds(at.Value),
                                                 nonce,
                                                 challenge);

                Error = null;
                return true;

            }
            catch (Exception e) when (e is CBORException or COSEException or InvalidOperationException or FormatException or OverflowException or ArgumentOutOfRangeException)
            {
                Error = $"It is no station challenge: {e.Message}";
                return false;
            }

        }

        #endregion

        #region Answers(Nonce)

        /// <summary>
        /// Whether it answers the given nonce of the app: a challenge given to
        /// somebody else is no answer to this one.
        /// </summary>
        public Boolean Answers(Byte[] Nonce)
            => Nonce is not null && Nonce.AsSpan().SequenceEqual(this.Nonce);

        #endregion

        #region IsSignedBy(PublicKey)

        /// <summary>
        /// Whether the given key signed it: for a station key the app knows by
        /// itself, or one without a certificate.
        /// </summary>
        public Boolean IsSignedBy(AsymmetricKeyParameter PublicKey)
        {
            try
            {
                return Message.Verify(PublicKey, ExpectedAlgorithm: Algorithm);
            }
            catch (Exception e) when (e is COSEException or InvalidOperationException or ArgumentException or InvalidCastException)
            {
                return false;
            }
        }

        #endregion

        #region IsSignedFor(CPORoots, out Signer, out Error, At = null)

        /// <summary>
        /// Whether it is signed by a key whose certificate leads up to one of
        /// the given roots of a CPO, at the given time - now by default.
        /// </summary>
        public Boolean IsSignedFor(IEnumerable<X509Certificate>             CPORoots,
                                   [NotNullWhen(true)]  out X509Certificate?  Signer,
                                   [NotNullWhen(false)] out String?           Error,
                                   DateTimeOffset?                            At   = null)
        {

            Signer = null;

            if (Message.CertificateChain is null)
            {
                Error = "The station signed without a certificate: its key has none yet.";
                return false;
            }

            try
            {
                return Message.VerifyWithCertificateChain(CPORoots, out Signer, out Error, ExpectedAlgorithm: Algorithm, At: At);
            }
            catch (Exception e) when (e is COSEException or InvalidOperationException or ArgumentException)
            {
                Error = e.Message;
                return false;
            }

        }

        #endregion

    }

}

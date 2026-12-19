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

using Org.BouncyCastle.Asn1.X509;
using Org.BouncyCastle.Crypto;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Security;

using org.GraphDefined.Vanaheimr.Illias;
using org.GraphDefined.Vanaheimr.COSE;

#endregion

namespace cloud.charging.open.protocols.WWCP.ChargingTickets
{

    /// <summary>
    /// The signature algorithms of the account keys, the ticket keys, and
    /// this EMSP's own two keys - which of them there are, and how a key
    /// says which one it is.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Two: ML-DSA-44 and Ed25519 as one composite [RFC 10073; COSE alg -58,
    /// draft-ietf-jose-pq-composite-sigs], which a quantum computer has to
    /// break twice, and ES256 - ECDSA on P-256 - of the keys made before.
    /// </para>
    /// <para>
    /// Which of them an EMSP accepts is its configuration's
    /// (contracts.signatureAlgorithms): the composite alone, unless the file
    /// lists ES256 as well. The first one listed is what this EMSP makes its
    /// own keys of.
    /// </para>
    /// </remarks>
    public static class TicketAlgorithms
    {

        #region Data

        /// <summary>
        /// Every algorithm a key may be of here, in the order of preference.
        /// </summary>
        public static IReadOnlyList<COSEAlgorithm>  Known    { get; } = [ COSEAlgorithm.MLDsa44Ed25519, COSEAlgorithm.ES256 ];

        /// <summary>
        /// What is accepted where the configuration says nothing: the
        /// composite alone.
        /// </summary>
        public static IReadOnlyList<COSEAlgorithm>  Default  { get; } = [ COSEAlgorithm.MLDsa44Ed25519 ];

        #endregion


        #region (static) TryParse(Name, out Algorithm)

        /// <summary>
        /// One of the known algorithms by its name: "ML-DSA-44-Ed25519" or
        /// "ES256", in any case.
        /// </summary>
        public static Boolean TryParse(String?             Name,
                                       out COSEAlgorithm   Algorithm)
        {

            foreach (var known in Known)
            {
                if (String.Equals(known.Name, Name?.Trim(), StringComparison.OrdinalIgnoreCase))
                {
                    Algorithm = known;
                    return true;
                }
            }

            Algorithm = default;
            return false;

        }

        #endregion

        #region (static) Names(Algorithms)

        /// <summary>
        /// The names of the given algorithms, as a sentence lists them.
        /// </summary>
        public static String Names(IEnumerable<COSEAlgorithm> Algorithms)
            => String.Join(", ", Algorithms.Select(algorithm => algorithm.Name));

        #endregion

        #region (static) FileSuffix(Algorithm)

        /// <summary>
        /// What the files of one of this EMSP's own keys of the given
        /// algorithm have in their names after its name: nothing for ES256,
        /// whose files were there before any other algorithm was, so that
        /// they are read as they were.
        /// </summary>
        public static String FileSuffix(COSEAlgorithm Algorithm)

            => Algorithm == COSEAlgorithm.ES256
                   ? ""
                   : "." + Algorithm.Name.ToLowerInvariant();

        #endregion


        #region (static) OfCOSEKey(Key)

        /// <summary>
        /// The algorithm of a public COSE_Key, where it is a known one and
        /// whole: an EC2 key on P-256 for ES256, an AKP key that names
        /// ML-DSA-44-Ed25519 for the composite. Null otherwise.
        /// </summary>
        public static COSEAlgorithm? OfCOSEKey(COSEKey Key)
        {

            if (Key.KeyType == COSEKeyType.EC2 && Key.Curve == COSECurve.P256 && Key.X?.Length == 32 && Key.Y?.Length == 32 &&
                (Key.Algorithm is null || Key.Algorithm == COSEAlgorithm.ES256))
                return COSEAlgorithm.ES256;

            if (Key.KeyType == COSEKeyType.AKP && Key.Algorithm == COSEAlgorithm.MLDsa44Ed25519 &&
                Key.Pub?.Length == CompositeMLDsaParameters.MLDsa44Ed25519.PublicKeySize)
                return COSEAlgorithm.MLDsa44Ed25519;

            return null;

        }

        #endregion

        #region (static) TryReadPublicKey(SubjectPublicKeyInfo, out Algorithm, out PublicKey)

        /// <summary>
        /// The algorithm and the public key of a certificate or a signing
        /// request, where it is a key of a known algorithm.
        /// </summary>
        public static Boolean TryReadPublicKey(SubjectPublicKeyInfo                                 SubjectPublicKeyInfo,
                                               out COSEAlgorithm                                    Algorithm,
                                               [NotNullWhen(true)] out AsymmetricKeyParameter?      PublicKey)
        {

            Algorithm  = default;
            PublicKey  = null;

            if (CompositeMLDsaX509.TryParsePublicKey(SubjectPublicKeyInfo, out var composite))
            {

                if (COSEAlgorithm.TryGetFor(composite.Parameters) is not COSEAlgorithm algorithm || !Known.Contains(algorithm))
                    return false;

                Algorithm  = algorithm;
                PublicKey  = composite;
                return true;

            }

            try
            {

                if (PublicKeyFactory.CreateKey(SubjectPublicKeyInfo) is ECPublicKeyParameters ec &&
                    ec.Parameters.Curve.FieldSize == 256 &&
                    ec.PublicKeyParamSet?.Id == "1.2.840.10045.3.1.7")
                {
                    Algorithm  = COSEAlgorithm.ES256;
                    PublicKey  = ec;
                    return true;
                }

            }
            catch (Exception e) when (e is ArgumentException or InvalidOperationException or SecurityUtilityException or IOException or InvalidCastException)
            { }

            return false;

        }

        #endregion

    }

}

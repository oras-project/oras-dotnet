// Copyright The ORAS Authors.
// Licensed under the Apache License, Version 2.0 (the "License");
// you may not use this file except in compliance with the License.
// You may obtain a copy of the License at
//
// http://www.apache.org/licenses/LICENSE-2.0
//
// Unless required by applicable law or agreed to in writing, software
// distributed under the License is distributed on an "AS IS" BASIS,
// WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied.
// See the License for the specific language governing permissions and
// limitations under the License.

using OrasProject.Oras.Content.Exceptions;
using System;
using System.Buffers;
using System.Security.Cryptography;

namespace OrasProject.Oras.Content;

internal static class Digest
{
    // Valid characters for the encoded portion of an OCI digest:
    // digest    ::= algorithm ":" encoded
    // algorithm ::= [a-z0-9]+ ( [.+_-] [a-z0-9]+ )*
    // encoded   ::= [a-zA-Z0-9=_-]+
    // Reference: https://github.com/opencontainers/image-spec/blob/v1.1.1/descriptor.md#digests
    private static readonly SearchValues<char> _validEncodedCharacters = SearchValues.Create(
        "abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789=_-");

    /// <summary>
    /// Verifies the digest header and throws an exception if it is invalid.
    /// </summary>
    /// <param name="digest"></param>
    internal static string Validate(string digest)
    {
        return TryValidate(digest, out var error)
            ? digest
            : throw new InvalidDigestException(error);
    }

    internal static bool TryValidate(string digest, out string error)
    {
        if (string.IsNullOrEmpty(digest))
        {
            error = "Digest is null or empty";
            return false;
        }

        ReadOnlySpan<char> span = digest.AsSpan();
        int colonIndex = span.IndexOf(':');
        if (colonIndex <= 0 || colonIndex == span.Length - 1)
        {
            error = $"Invalid digest: {digest}";
            return false;
        }

        ReadOnlySpan<char> algorithm = span[..colonIndex];
        ReadOnlySpan<char> encoded = span[(colonIndex + 1)..];
        if (!IsValidAlgorithm(algorithm) || encoded.ContainsAnyExcept(_validEncodedCharacters))
        {
            error = $"Invalid digest: {digest}";
            return false;
        }

        if (!algorithm.SequenceEqual("sha256") && !algorithm.SequenceEqual("sha512"))
        {
            error = $"Unrecognized, unregistered or unsupported digest algorithm: {algorithm}";
            return false;
        }

        error = string.Empty;
        return true;
    }

    private static bool IsValidAlgorithm(ReadOnlySpan<char> algorithm)
    {
        int i = 0;
        while (true)
        {
            if (i == algorithm.Length || !IsAsciiLowerOrDigit(algorithm[i]))
            {
                return false;
            }

            while (i < algorithm.Length && IsAsciiLowerOrDigit(algorithm[i]))
            {
                i++;
            }

            if (i == algorithm.Length)
            {
                return true;
            }

            if (algorithm[i] is not ('.' or '+' or '_' or '-'))
            {
                return false;
            }

            i++;
        }
    }

    private static bool IsAsciiLowerOrDigit(char c) =>
        char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c);

    /// <summary>
    /// Generates a SHA-256 digest from a byte array.
    /// </summary>
    /// <param name="content"></param>
    /// <returns></returns>
    internal static string ComputeSha256(byte[] content)
    {
        ArgumentNullException.ThrowIfNull(content);
        Span<byte> hash = stackalloc byte[SHA256.HashSizeInBytes];
        SHA256.HashData(content, hash);
#if NET9_0_OR_GREATER
        return $"sha256:{Convert.ToHexStringLower(hash)}";
#else
        return $"sha256:{Convert.ToHexString(hash).ToLowerInvariant()}";
#endif
    }
}

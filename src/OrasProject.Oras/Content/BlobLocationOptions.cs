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

namespace OrasProject.Oras.Content;

/// <summary>
/// Options for retrieving the location URL of a blob.
/// </summary>
/// <remarks>
/// These options apply only to blob location operations
/// (e.g., <c>GetBlobLocationAsync(Descriptor target, BlobLocationOptions options, ...)</c>).
/// Headers are sent to the registry only. They are not part of the returned location URL, so a
/// caller that requests that URL must add any headers it needs.
/// </remarks>
public class BlobLocationOptions : RequestOptions
{
}

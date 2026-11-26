using System;
using System.IO;
using System.Text;

namespace Companion.AI.Net
{
    /// <summary>
    /// A multipart/form-data body (RFC 7578), as an OpenAI-style <c>/v1/audio/transcriptions</c> takes it: text fields and
    /// one or more files. Built engine-free so the request a client sends is testable byte for byte.
    /// </summary>
    public sealed class MultipartForm
    {
        private readonly MemoryStream _body = new MemoryStream();
        private bool _closed;

        /// <param name="boundary">The part boundary; null makes a random one. Tests pass a fixed one.</param>
        public MultipartForm(string boundary = null)
        {
            Boundary = string.IsNullOrEmpty(boundary) ? "----companion" + Guid.NewGuid().ToString("N") : boundary;
            if (Boundary.Length > 70) throw new ArgumentException("A boundary has at most 70 characters.", nameof(boundary));
        }

        public string Boundary { get; }

        public string ContentType => "multipart/form-data; boundary=" + Boundary;

        public MultipartForm AddField(string name, string value)
        {
            StartPart("Content-Disposition: form-data; name=\"" + Escape(name) + "\"\r\n\r\n");
            Write(value ?? string.Empty);
            Write("\r\n");
            return this;
        }

        public MultipartForm AddFile(string name, string fileName, string contentType, byte[] data)
        {
            StartPart("Content-Disposition: form-data; name=\"" + Escape(name) + "\"; filename=\"" + Escape(fileName) + "\"\r\n" +
                      "Content-Type: " + (string.IsNullOrWhiteSpace(contentType) ? "application/octet-stream" : contentType) + "\r\n\r\n");
            if (data != null && data.Length > 0) _body.Write(data, 0, data.Length);
            Write("\r\n");
            return this;
        }

        /// <summary>The finished body. Nothing can be added afterwards.</summary>
        public byte[] ToBytes()
        {
            if (!_closed)
            {
                Write("--" + Boundary + "--\r\n");
                _closed = true;
            }
            return _body.ToArray();
        }

        private void StartPart(string headers)
        {
            if (_closed) throw new InvalidOperationException("The form is finished.");
            Write("--" + Boundary + "\r\n");
            Write(headers);
        }

        private void Write(string text)
        {
            var bytes = Encoding.UTF8.GetBytes(text);
            _body.Write(bytes, 0, bytes.Length);
        }

        // Quotes and line breaks cannot appear in a quoted header value.
        private static string Escape(string value) =>
            (value ?? string.Empty).Replace("\"", "%22").Replace("\r", "%0D").Replace("\n", "%0A");
    }
}

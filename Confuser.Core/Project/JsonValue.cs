using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace Confuser.Core.Project {
	internal enum JsonKind {
		Null,
		Boolean,
		Number,
		String,
		Array,
		Object
	}

	/// <summary>
	///     Minimal strict JSON DOM used by the JSON project format (no comments, no trailing commas).
	/// </summary>
	internal sealed class JsonValue {
		readonly JsonKind kind;
		readonly bool boolValue;
		readonly double numberValue;
		readonly string stringValue;
		readonly List<JsonValue> arrayValue;
		readonly SortedDictionary<string, JsonValue> objectValue;

		JsonValue(JsonKind kind) {
			this.kind = kind;
			if (kind == JsonKind.Array)
				arrayValue = new List<JsonValue>();
			else if (kind == JsonKind.Object)
				objectValue = new SortedDictionary<string, JsonValue>(StringComparer.Ordinal);
		}

		JsonValue(bool value) : this(JsonKind.Boolean) {
			boolValue = value;
		}

		JsonValue(double value) : this(JsonKind.Number) {
			numberValue = value;
		}

		JsonValue(string value) : this(JsonKind.String) {
			stringValue = value ?? string.Empty;
		}

		public JsonKind Kind {
			get { return kind; }
		}

		public bool IsNull {
			get { return kind == JsonKind.Null; }
		}

		public static JsonValue Null {
			get { return new JsonValue(JsonKind.Null); }
		}

		public static JsonValue From(bool value) {
			return new JsonValue(value);
		}

		public static JsonValue From(double value) {
			return new JsonValue(value);
		}

		public static JsonValue From(string value) {
			return new JsonValue(value);
		}

		public static JsonValue NewArray() {
			return new JsonValue(JsonKind.Array);
		}

		public static JsonValue NewObject() {
			return new JsonValue(JsonKind.Object);
		}

		public JsonValue Add(JsonValue value) {
			if (arrayValue == null)
				throw new InvalidOperationException("Not an array.");
			arrayValue.Add(value ?? Null);
			return this;
		}

		public JsonValue Add(string name, JsonValue value) {
			if (objectValue == null)
				throw new InvalidOperationException("Not an object.");
			objectValue[name] = value ?? Null;
			return this;
		}

		public JsonValue Get(string name) {
			if (objectValue == null || name == null)
				return null;
			JsonValue value;
			return objectValue.TryGetValue(name, out value) ? value : null;
		}

		public IEnumerable<JsonValue> Items {
			get {
				if (arrayValue == null)
					return new JsonValue[0];
				return arrayValue;
			}
		}

		public IEnumerable<KeyValuePair<string, JsonValue>> Properties {
			get {
				if (objectValue == null)
					return new KeyValuePair<string, JsonValue>[0];
				return objectValue;
			}
		}

		public string AsString(string defaultValue = null) {
			if (kind == JsonKind.String)
				return stringValue;
			if (kind == JsonKind.Boolean)
				return boolValue ? "true" : "false";
			if (kind == JsonKind.Number)
				return FormatNumber(numberValue);
			return defaultValue;
		}

		public bool AsBool(bool defaultValue = false) {
			if (kind == JsonKind.Boolean)
				return boolValue;
			return defaultValue;
		}

		public double AsDouble(double defaultValue = 0) {
			if (kind == JsonKind.Number)
				return numberValue;
			return defaultValue;
		}

		public int AsInt(int defaultValue = 0) {
			if (kind != JsonKind.Number)
				return defaultValue;
			return (int)Math.Round(numberValue, MidpointRounding.AwayFromZero);
		}

		public static JsonValue Parse(string text) {
			if (text == null)
				throw new JsonParseException("JSON text is null.");
			return new Parser(text).Parse();
		}

		public string ToJson(bool indented = true) {
			var builder = new StringBuilder();
			Write(builder, this, indented, 0);
			return builder.ToString();
		}

		static void Write(StringBuilder builder, JsonValue value, bool indented, int depth) {
			if (value == null) {
				builder.Append("null");
				return;
			}
			switch (value.kind) {
				case JsonKind.Null:
					builder.Append("null");
					break;
				case JsonKind.Boolean:
					builder.Append(value.boolValue ? "true" : "false");
					break;
				case JsonKind.Number:
					builder.Append(FormatNumber(value.numberValue));
					break;
				case JsonKind.String:
					WriteString(builder, value.stringValue);
					break;
				case JsonKind.Array:
					WriteArray(builder, value.arrayValue, indented, depth);
					break;
				case JsonKind.Object:
					WriteObject(builder, value.objectValue, indented, depth);
					break;
			}
		}

		static void WriteArray(StringBuilder builder, List<JsonValue> items, bool indented, int depth) {
			if (items.Count == 0) {
				builder.Append("[]");
				return;
			}
			builder.Append('[');
			for (int i = 0; i < items.Count; i++) {
				if (i > 0)
					builder.Append(',');
				if (indented) {
					builder.Append('\n');
					AppendIndent(builder, depth + 1);
				}
				Write(builder, items[i], indented, depth + 1);
			}
			if (indented) {
				builder.Append('\n');
				AppendIndent(builder, depth);
			}
			builder.Append(']');
		}

		static void WriteObject(StringBuilder builder, SortedDictionary<string, JsonValue> properties, bool indented, int depth) {
			if (properties.Count == 0) {
				builder.Append("{}");
				return;
			}
			builder.Append('{');
			bool first = true;
			foreach (KeyValuePair<string, JsonValue> property in properties) {
				if (!first)
					builder.Append(',');
				first = false;
				if (indented) {
					builder.Append('\n');
					AppendIndent(builder, depth + 1);
				}
				WriteString(builder, property.Key);
				builder.Append(indented ? ": " : ":");
				Write(builder, property.Value, indented, depth + 1);
			}
			if (indented) {
				builder.Append('\n');
				AppendIndent(builder, depth);
			}
			builder.Append('}');
		}

		static void AppendIndent(StringBuilder builder, int depth) {
			builder.Append(' ', depth * 2);
		}

		static string FormatNumber(double value) {
			if (double.IsNaN(value) || double.IsInfinity(value))
				throw new JsonParseException("JSON cannot represent NaN or Infinity.");
			if (Math.Abs(value) <= 9007199254740992d && value == Math.Truncate(value))
				return ((long)value).ToString(CultureInfo.InvariantCulture);
			return value.ToString("R", CultureInfo.InvariantCulture);
		}

		static void WriteString(StringBuilder builder, string value) {
			builder.Append('"');
			for (int i = 0; i < value.Length; i++) {
				char c = value[i];
				switch (c) {
					case '"':
						builder.Append("\\\"");
						break;
					case '\\':
						builder.Append("\\\\");
						break;
					case '\b':
						builder.Append("\\b");
						break;
					case '\f':
						builder.Append("\\f");
						break;
					case '\n':
						builder.Append("\\n");
						break;
					case '\r':
						builder.Append("\\r");
						break;
					case '\t':
						builder.Append("\\t");
						break;
					default:
						if (c < 0x20)
							builder.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
						else
							builder.Append(c);
						break;
				}
			}
			builder.Append('"');
		}

		sealed class Parser {
			readonly string text;
			int position;

			public Parser(string text) {
				this.text = text;
			}

			public JsonValue Parse() {
				SkipWhitespace();
				JsonValue value = ParseValue();
				SkipWhitespace();
				if (position != text.Length)
					throw Error("Unexpected trailing content.");
				return value;
			}

			JsonValue ParseValue() {
				SkipWhitespace();
				if (position >= text.Length)
					throw Error("Unexpected end of JSON.");

				char c = text[position];
				switch (c) {
					case '{':
						return ParseObject();
					case '[':
						return ParseArray();
					case '"':
						return From(ParseString());
					case 't':
						ExpectLiteral("true");
						return From(true);
					case 'f':
						ExpectLiteral("false");
						return From(false);
					case 'n':
						ExpectLiteral("null");
						return Null;
					default:
						if (c == '-' || (c >= '0' && c <= '9'))
							return From(ParseNumber());
						throw Error("Unexpected character '" + c + "'.");
				}
			}

			JsonValue ParseObject() {
				var value = NewObject();
				position++;
				SkipWhitespace();
				if (TryConsume('}'))
					return value;

				while (true) {
					SkipWhitespace();
					if (position >= text.Length || text[position] != '"')
						throw Error("Expected a property name.");
					string name = ParseString();
					SkipWhitespace();
					if (!TryConsume(':'))
						throw Error("Expected ':' after property name.");
					JsonValue propertyValue = ParseValue();
					if (value.Get(name) != null)
						throw Error("Duplicate property '" + name + "'.");
					value.Add(name, propertyValue);
					SkipWhitespace();
					if (TryConsume('}'))
						return value;
					if (!TryConsume(','))
						throw Error("Expected ',' or '}'.");
				}
			}

			JsonValue ParseArray() {
				var value = NewArray();
				position++;
				SkipWhitespace();
				if (TryConsume(']'))
					return value;

				while (true) {
					value.Add(ParseValue());
					SkipWhitespace();
					if (TryConsume(']'))
						return value;
					if (!TryConsume(','))
						throw Error("Expected ',' or ']'.");
				}
			}

			string ParseString() {
				if (!TryConsume('"'))
					throw Error("Expected a string.");
				var builder = new StringBuilder();
				while (true) {
					if (position >= text.Length)
						throw Error("Unterminated string.");
					char c = text[position++];
					if (c == '"')
						return builder.ToString();
					if (c < 0x20)
						throw Error("Unescaped control character in string.");
					if (c != '\\') {
						builder.Append(c);
						continue;
					}
					if (position >= text.Length)
						throw Error("Unterminated escape sequence.");
					char escape = text[position++];
					switch (escape) {
						case '"': builder.Append('"'); break;
						case '\\': builder.Append('\\'); break;
						case '/': builder.Append('/'); break;
						case 'b': builder.Append('\b'); break;
						case 'f': builder.Append('\f'); break;
						case 'n': builder.Append('\n'); break;
						case 'r': builder.Append('\r'); break;
						case 't': builder.Append('\t'); break;
						case 'u':
							if (position + 4 > text.Length)
								throw Error("Invalid unicode escape.");
							int code;
							if (!int.TryParse(text.Substring(position, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out code))
								throw Error("Invalid unicode escape.");
							position += 4;
							builder.Append((char)code);
							break;
						default:
							throw Error("Invalid escape sequence '\\" + escape + "'.");
					}
				}
			}

			double ParseNumber() {
				int start = position;
				if (text[position] == '-')
					position++;
				if (position >= text.Length)
					throw Error("Invalid number.");

				if (text[position] == '0') {
					position++;
				}
				else {
					if (!IsDigit(text[position]))
						throw Error("Invalid number.");
					while (position < text.Length && IsDigit(text[position]))
						position++;
				}

				if (position < text.Length && text[position] == '.') {
					position++;
					if (position >= text.Length || !IsDigit(text[position]))
						throw Error("Invalid number fraction.");
					while (position < text.Length && IsDigit(text[position]))
						position++;
				}

				if (position < text.Length && (text[position] == 'e' || text[position] == 'E')) {
					position++;
					if (position < text.Length && (text[position] == '+' || text[position] == '-'))
						position++;
					if (position >= text.Length || !IsDigit(text[position]))
						throw Error("Invalid number exponent.");
					while (position < text.Length && IsDigit(text[position]))
						position++;
				}

				string raw = text.Substring(start, position - start);
				double value;
				if (!double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out value))
					throw Error("Invalid number '" + raw + "'.");
				return value;
			}

			void ExpectLiteral(string literal) {
				if (position + literal.Length > text.Length ||
				    string.CompareOrdinal(text, position, literal, 0, literal.Length) != 0)
					throw Error("Invalid literal.");
				position += literal.Length;
			}

			void SkipWhitespace() {
				while (position < text.Length) {
					char c = text[position];
					if (c == ' ' || c == '\t' || c == '\r' || c == '\n')
						position++;
					else
						break;
				}
			}

			bool TryConsume(char c) {
				if (position < text.Length && text[position] == c) {
					position++;
					return true;
				}
				return false;
			}

			static bool IsDigit(char c) {
				return c >= '0' && c <= '9';
			}

			JsonParseException Error(string message) {
				return new JsonParseException(message + " (position " + position + ")");
			}
		}
	}

	/// <summary>
	///     Thrown when a JSON document cannot be parsed.
	/// </summary>
	public class JsonParseException : Exception {
		/// <summary>Initializes a new parse exception.</summary>
		public JsonParseException(string message) : base(message) { }
	}
}

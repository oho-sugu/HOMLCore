#include <JavaScriptCore/JavaScriptCore.h>
#include <string>

struct HomlContext {
    JSGlobalContextRef context;
    std::string output;
};

static size_t Utf8Length(JSStringRef text, size_t limit) {
    const auto length = JSStringGetLength(text);
    if (length > limit)
        return limit + 1;

    const auto characters = JSStringGetCharactersPtr(text);
    size_t bytes = 0;
    for (size_t i = 0; i < length && bytes <= limit; ++i) {
        const auto code = characters[i];
        if (code == 0)
            return limit + 1; // The native bridge passes null-terminated strings.
        if (code >= 0xD800 && code <= 0xDFFF) {
            if (code > 0xDBFF || ++i == length ||
                characters[i] < 0xDC00 || characters[i] > 0xDFFF)
                return limit + 1;
            bytes += 4;
        } else {
            bytes += code < 0x80 ? 1 : code < 0x800 ? 2 : 3;
        }
    }
    return bytes;
}

static bool CopyValue(JSContextRef context, JSValueRef value, size_t limit, std::string &target) {
    if (!value)
        return false;

    auto text = JSValueToStringCopy(context, value, nullptr);
    if (!text)
        return false;

    bool copied = false;
    const auto bytes = Utf8Length(text, limit);
    if (bytes <= limit) {
        target.resize(bytes + 1);
        auto size = JSStringGetUTF8CString(text, &target[0], target.size());
        copied = size == bytes + 1;
        if (copied)
            target.resize(size - 1);
    }

    JSStringRelease(text);
    return copied;
}

extern "C" HomlContext *HomlJscCreate() {
    auto context = JSGlobalContextCreate(nullptr);
    return context ? new HomlContext{context, {}} : nullptr;
}

extern "C" const char *HomlJscEvaluate(HomlContext *state, const JSChar *characters,
                                        int length, int resultLimit, const char **result) {
    *result = nullptr;
    auto source = JSStringCreateWithCharacters(characters, length);
    JSValueRef exception = nullptr;
    auto value = JSEvaluateScript(state->context, source, nullptr, nullptr, 1, &exception);
    JSStringRelease(source);
    if (exception) {
        if (!CopyValue(state->context, exception, 4096, state->output))
            state->output = "JavaScriptCore returned an exception.";
        return state->output.c_str();
    }

    if (resultLimit > 0) {
        if (!value || !JSValueIsString(state->context, value) ||
            !CopyValue(state->context, value, resultLimit, state->output))
            return "JavaScriptCore returned an invalid or oversized command batch.";

        *result = state->output.c_str();
    }
    return nullptr;
}

extern "C" void HomlJscDestroy(HomlContext *state) {
    JSGlobalContextRelease(state->context);
    delete state;
}

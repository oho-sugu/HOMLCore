#include <JavaScriptCore/JavaScriptCore.h>
#include <string>

struct HomlContext {
    JSGlobalContextRef context;
    std::string output;
};

static bool CopyValue(JSContextRef context, JSValueRef value, size_t limit, std::string &target) {
    if (!value)
        return false;

    auto text = JSValueToStringCopy(context, value, nullptr);
    if (!text)
        return false;

    bool copied = false;
    if (JSStringGetLength(text) <= limit) {
        target.resize(JSStringGetMaximumUTF8CStringSize(text));
        auto size = JSStringGetUTF8CString(text, &target[0], target.size());
        copied = size != 0 && size - 1 <= limit;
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

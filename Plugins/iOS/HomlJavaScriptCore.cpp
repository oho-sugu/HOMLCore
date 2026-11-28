#include <JavaScriptCore/JavaScriptCore.h>
#include <cmath>
#include <limits>
#include <string>

using PositionCallback = int (*)(void *, const char *, float, float, float);

struct HomlContext {
    JSGlobalContextRef context;
    PositionCallback callback;
    void *userData;
    std::string error;
};

static std::string CopyString(JSStringRef value) {
    if (!value)
        return {};
    std::string result(JSStringGetMaximumUTF8CStringSize(value), '\0');
    size_t size = JSStringGetUTF8CString(value, &result[0], result.size());
    result.resize(size > 0 ? size - 1 : 0);
    return result;
}

static JSValueRef SetPosition(JSContextRef context, JSObjectRef function, JSObjectRef,
                              size_t count, const JSValueRef arguments[], JSValueRef *) {
    if (count != 4 || !JSValueIsString(context, arguments[0]))
        return JSValueMakeBoolean(context, false);

    float position[3];
    for (size_t i = 0; i < 3; ++i) {
        if (!JSValueIsNumber(context, arguments[i + 1]))
            return JSValueMakeBoolean(context, false);
        auto value = JSValueToNumber(context, arguments[i + 1], nullptr);
        if (!std::isfinite(value) || std::abs(value) > std::numeric_limits<float>::max())
            return JSValueMakeBoolean(context, false);
        position[i] = static_cast<float>(value);
    }

    auto id = JSValueToStringCopy(context, arguments[0], nullptr);
    auto name = CopyString(id);
    if (id)
        JSStringRelease(id);
    if (name.empty() || name.find('\0') != std::string::npos)
        return JSValueMakeBoolean(context, false);

    auto state = static_cast<HomlContext *>(JSObjectGetPrivate(function));
    return JSValueMakeBoolean(context,
        state->callback(state->userData, name.c_str(), position[0], position[1], position[2]) != 0);
}

extern "C" HomlContext *HomlJscCreate(PositionCallback callback, void *userData) {
    auto context = JSGlobalContextCreate(nullptr);
    if (!context)
        return nullptr;

    auto state = new HomlContext{context, callback, userData, {}};
    JSClassDefinition definition = kJSClassDefinitionEmpty;
    definition.callAsFunction = SetPosition;
    auto functionClass = JSClassCreate(&definition);
    auto function = JSObjectMake(context, functionClass, state);
    JSClassRelease(functionClass);

    auto api = JSObjectMake(context, nullptr, nullptr);
    auto method = JSStringCreateWithUTF8CString("setPosition");
    auto property = JSStringCreateWithUTF8CString("homl");
    auto flags = kJSPropertyAttributeReadOnly | kJSPropertyAttributeDontDelete;
    JSObjectSetProperty(context, api, method, function, flags, nullptr);
    JSObjectSetProperty(context, JSContextGetGlobalObject(context), property, api, flags, nullptr);
    JSStringRelease(method);
    JSStringRelease(property);
    return state;
}

extern "C" const char *HomlJscEvaluate(HomlContext *state, const JSChar *characters, int length) {
    // C# passes UTF-16 code units with an explicit length, including embedded NULs.
    auto source = JSStringCreateWithCharacters(characters, length);
    JSValueRef exception = nullptr;
    JSEvaluateScript(state->context, source, nullptr, nullptr, 1, &exception);
    JSStringRelease(source);
    if (!exception)
        return nullptr;

    auto message = JSValueToStringCopy(state->context, exception, nullptr);
    state->error = message ? CopyString(message) : "JavaScriptCore returned an exception.";
    if (message)
        JSStringRelease(message);
    return state->error.c_str();
}

extern "C" void HomlJscDestroy(HomlContext *state) {
    JSGlobalContextRelease(state->context);
    delete state;
}

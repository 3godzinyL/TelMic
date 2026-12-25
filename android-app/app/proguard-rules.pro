# TelMic — reguły ProGuard
-keep class pl.telmic.audio.OpusCodec { *; }
-keep class pl.telmic.audio.OpusCodec$* { *; }
# Zachowaj nazwy natywne JNI
-keepnames class * { native <methods>; }
# Kotlin coroutines / serialization
-dontwarn org.bouncycastle.**
-dontwarn org.conscrypt.**
-keepattributes *Annotation*,Signature

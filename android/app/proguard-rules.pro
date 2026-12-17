# org.json and OkHttp ship their own rules; zxing's embedded scanner is referenced by class name in the manifest.
-keep class com.journeyapps.barcodescanner.** { *; }
-dontwarn org.conscrypt.**
-dontwarn org.bouncycastle.**
-dontwarn org.openjsse.**

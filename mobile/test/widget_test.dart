import 'package:flutter/material.dart';
import 'package:flutter_bloc/flutter_bloc.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:mobile/app.dart';
import 'package:mobile/core/cache/cache_helper.dart';
import 'package:mobile/core/di/injection_container.dart' as di;
import 'package:mobile/core/i18n/controller/locale_cubit.dart';
import 'package:mobile/core/i18n/strings.g.dart';
import 'package:mobile/core/location/cubit/location_cubit.dart';
import 'package:mobile/core/location/repository/location_repository.dart';
import 'package:mobile/core/theme/cubit/theme_cubit.dart';
import 'package:shared_preferences/shared_preferences.dart';

void main() {
  setUpAll(() async {
    TestWidgetsFlutterBinding.ensureInitialized();
    SharedPreferences.setMockInitialValues({});
    LocaleSettings.setLocale(AppLocale.en);
    await CacheHelper.initialize();
    await di.init();
  });

  testWidgets('App builds and renders MaterialApp', (
    WidgetTester tester,
  ) async {
    final originalOnError = FlutterError.onError;
    FlutterError.onError = (FlutterErrorDetails details) {
      if (details.exceptionAsString().contains('A RenderFlex overflowed')) {
        return;
      }
      originalOnError?.call(details);
    };
    addTearDown(() => FlutterError.onError = originalOnError);

    tester.view.physicalSize = const Size(375, 812);
    tester.view.devicePixelRatio = 1.0;
    addTearDown(tester.view.resetPhysicalSize);
    await tester.pumpWidget(
      MultiBlocProvider(
        providers: [
          BlocProvider(create: (context) => LocaleCubit()),
          BlocProvider(create: (context) => ThemeCubit()),
          BlocProvider(
            create: (context) => LocationCubit(LocationRepositoryImpl()),
          ),
        ],
        child: TranslationProvider(child: const MyApp()),
      ),
    );

    await tester.pump();

    expect(find.byType(MaterialApp), findsOneWidget);
  });
}

//! delete this screen if you don't need it

import 'package:flutter/material.dart';
import 'package:flutter_bloc/flutter_bloc.dart';
import 'package:flutter_screenutil/flutter_screenutil.dart';
import 'package:go_router/go_router.dart';
import 'package:mobile/core/i18n/controller/locale_cubit.dart';
import 'package:mobile/core/i18n/strings.g.dart';
import 'package:mobile/core/routes/app_router.dart';
import 'package:mobile/core/theme/cubit/theme_cubit.dart';
import 'package:mobile/core/utils/extensions.dart';
import 'package:mobile/core/widgets/buttons/custom_button.dart';
import 'package:mobile/core/widgets/loaders/three_dots_loading_overlay.dart';
import 'package:mobile/features/auth/presentation/cubit/auth_cubit.dart';
import 'package:mobile/generated/style_atoms.dart';

class DemoScreen extends StatelessWidget {
  const DemoScreen({super.key});

  @override
  Widget build(BuildContext context) {
    final isDark = Theme.of(context).brightness == Brightness.dark;
    return BlocConsumer<AuthCubit, AuthState>(
      listener: (context, state) {
        if (state is AuthLoggedOut) {
          context.go(AppRouter.login);
        } else if (state is AuthError) {
          context.showErrorSnackBar(state.message);
        } else if (state is AuthSuccess) {
          context.showSuccessSnackBar('Hello ${state.user.fullName}');
        }
      },
      builder: (context, state) {
        return Stack(
          children: [
            Padding(
              padding: EdgeInsets.symmetric(horizontal: 24.w),
              child: Column(
                mainAxisAlignment: MainAxisAlignment.center,
                children: [
                  if (state is AuthSuccess) ...[
                    Text(
                      state.user.fullName,
                      style: context.bold20.copyWith(
                        color: context.colorScheme.onSurface,
                      ),
                    ),
                    SizedBox(height: 8.h),
                    Text(
                      state.user.email,
                      style: context.regular14.copyWith(
                        color: context.colorScheme.onSurfaceVariant,
                      ),
                    ),
                    SizedBox(height: 32.h),
                  ],
                  CustomAppButton(
                    text: 'Get User Data (Demo /me)',
                    onPressed: () {
                      context.read<AuthCubit>().getCurrentUser();
                    },
                  ),
                  SizedBox(height: 16.h),
                  CustomAppButton(
                    text: 'Logout',
                    backgroundColor: context.colorScheme.error,
                    onPressed: () {
                      context.read<AuthCubit>().logout();
                    },
                  ),
                  IconButton(
                    onPressed: () => context.read<ThemeCubit>().toggleTheme(),
                    icon: Icon(
                      isDark
                          ? Icons.light_mode_rounded
                          : Icons.dark_mode_rounded,
                      color: context.colorScheme.onSurface,
                    ),
                    tooltip: 'Toggle Theme',
                  ),
                  CustomAppButton(
                    text: "change language",
                    onPressed: () {
                      context.read<LocaleCubit>().changeLanguage(
                        context.read<LocaleCubit>().state == AppLocale.en
                            ? AppLocale.ar
                            : AppLocale.en,
                      );
                    },
                  ),
                ],
              ),
            ),
            if (state is AuthLoading) const ThreeDotsLoadingOverlay(),
          ],
        );
      },
    );
  }
}

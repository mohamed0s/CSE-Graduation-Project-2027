import 'package:dartz/dartz.dart';
import 'package:mobile/core/cache/cache_helper.dart';
import 'package:mobile/core/cache/shared_preferences_key.dart';
import 'package:mobile/core/errors/exceptions.dart';
import 'package:mobile/core/errors/failure.dart';
import '../../domain/entities/user_entity.dart';
import '../../domain/repositories/auth_repository.dart';
import '../datasources/auth_remote_datasource.dart';
import '../models/auth_response_model.dart';

class AuthRepositoryImpl implements AuthRepository {
  final AuthRemoteDataSource remoteDataSource;

  AuthRepositoryImpl({required this.remoteDataSource});

  @override
  Future<Either<Failure, UserEntity>> login({
    required String phoneNumber,
    required String password,
  }) async {
    try {
      final authResponse = await remoteDataSource.login(
        phoneNumber: phoneNumber,
        password: password,
      );
      await _saveSession(authResponse);
      return Right(authResponse.user);
    } on NetworkException catch (e) {
      return Left(NetworkFailure(message: e.message));
    } on AppException catch (e) {
      return Left(ServerFailure(message: e.message));
    }
  }

  @override
  Future<Either<Failure, UserEntity>> register({
    required String fullName,
    required String phoneNumber,
    required String email,
    required String password,
  }) async {
    try {
      final authResponse = await remoteDataSource.register(
        fullName: fullName,
        phoneNumber: phoneNumber,
        email: email,
        password: password,
      );
      await _saveSession(authResponse);
      return Right(authResponse.user);
    } on NetworkException catch (e) {
      return Left(NetworkFailure(message: e.message));
    } on AppException catch (e) {
      return Left(ServerFailure(message: e.message));
    }
  }

  @override
  Future<Either<Failure, UserEntity>> getCurrentUser() async {
    try {
      final user = await remoteDataSource.getCurrentUser();
      return Right(user);
    } on NetworkException catch (e) {
      return Left(NetworkFailure(message: e.message));
    } on AppException catch (e) {
      return Left(ServerFailure(message: e.message));
    }
  }

  @override
  Future<Either<Failure, void>> logout() async {
    try {
      final refreshToken =
          CacheHelper.instance.getDataString(
            key: SharedPreferencesKey.refreshtoken,
          ) ??
          '';
      if (refreshToken.isNotEmpty) {
        await remoteDataSource.logout(refreshToken);
      }
      await _clearSession();
      return const Right(null);
    } on AppException catch (e) {
      await _clearSession();
      return Left(ServerFailure(message: e.message));
    }
  }

  Future<void> _saveSession(AuthResponseModel response) async {
    await CacheHelper.instance.saveData(
      key: SharedPreferencesKey.accesstoken,
      value: response.accessToken,
    );
    await CacheHelper.instance.saveData(
      key: SharedPreferencesKey.refreshtoken,
      value: response.refreshToken,
    );
    await CacheHelper.instance.saveData(
      key: SharedPreferencesKey.isLogin,
      value: true,
    );
  }

  Future<void> _clearSession() async {
    await CacheHelper.instance.removeData(
      key: SharedPreferencesKey.accesstoken,
    );
    await CacheHelper.instance.removeData(
      key: SharedPreferencesKey.refreshtoken,
    );
    await CacheHelper.instance.saveData(
      key: SharedPreferencesKey.isLogin,
      value: false,
    );
  }
}

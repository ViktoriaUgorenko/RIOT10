pipeline {
    agent any

    options {
        timestamps()
        skipDefaultCheckout(true)
        disableConcurrentBuilds()
    }

    parameters {
        string(name: 'KUBE_CONTEXT', defaultValue: '', description: 'Optional kubectl context to select')
        string(name: 'DEPLOYMENT_NAME', defaultValue: 'flower-server', description: 'Kubernetes Deployment name')
        string(name: 'CONTAINER_NAME', defaultValue: 'server', description: 'Container name in the Deployment')
        booleanParam(name: 'LOAD_MINIKUBE_IMAGE', defaultValue: false, description: 'Load the image into Minikube before deployment')
    }

    environment {
        IMAGE_NAME = 'flower-server'
        IMAGE_TAG = "flower-server:${env.BUILD_NUMBER}"
        DOCKERFILE = 'Server/Dockerfile'
    }

    stages {
        stage('Checkout') {
            steps {
                checkout scm
                script {
                    runCommand('git rev-parse --abbrev-ref HEAD')
                    runCommand('git rev-parse HEAD')
                }
            }
        }

        stage('Tool Checks') {
            steps {
                script {
                    runCommand('dotnet --version')
                    runCommand('git --version')
                    runCommand('docker --version')
                    runCommand('docker info')
                    runCommand('kubectl version --client')
                }
            }
        }

        stage('Restore') {
            steps {
                script {
                    runCommand('dotnet restore DistributedSystem.sln')
                }
            }
        }

        stage('Build') {
            steps {
                script {
                    runCommand('dotnet build DistributedSystem.sln --configuration Release --no-restore')
                }
            }
        }

        stage('Test') {
            steps {
                script {
                    runCommand(
                        'dotnet test Tests/Tests.csproj --configuration Release --no-build --no-restore ' +
                        '--logger "trx;LogFileName=test-results.trx" --results-directory Tests/TestResults'
                    )
                }
            }
        }

        stage('Package') {
            steps {
                script {
                    runCommand(
                        "docker build --tag ${env.IMAGE_TAG} --file ${env.DOCKERFILE} ."
                    )
                    runCommand("docker image inspect ${env.IMAGE_TAG}")
                }
            }
        }

        stage('Deploy') {
            steps {
                script {
                    if (params.KUBE_CONTEXT?.trim()) {
                        runCommand("kubectl config use-context ${params.KUBE_CONTEXT}")
                    }

                    if (params.LOAD_MINIKUBE_IMAGE) {
                        runCommand("minikube image load ${env.IMAGE_TAG}")
                    }

                    runCommand(
                        "kubectl set image deployment/${params.DEPLOYMENT_NAME} " +
                        "${params.CONTAINER_NAME}=${env.IMAGE_TAG}"
                    )
                    runCommand(
                        "kubectl rollout status deployment/${params.DEPLOYMENT_NAME} --timeout=180s"
                    )
                    runCommand("kubectl get deployment ${params.DEPLOYMENT_NAME}")
                    runCommand("kubectl get pods -l app=${params.DEPLOYMENT_NAME}")
                }
            }
        }
    }

    post {
        always {
            archiveArtifacts(
                artifacts: 'Tests/TestResults/**/*.trx',
                allowEmptyArchive: true,
                fingerprint: true
            )
        }
        success {
            echo "Pipeline completed. Deployed image: ${env.IMAGE_TAG}"
        }
        failure {
            echo 'Pipeline failed. Check the Console Output and restore the source/test configuration if needed.'
        }
    }
}

def runCommand(String command) {
    if (isUnix()) {
        sh(command)
    } else {
        bat(command)
    }
}
